using System.Collections.Concurrent;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;
using BillBox.ReceiptScan.Templates;
using BillBox.ReceiptScan.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillBox.ReceiptScan;

public sealed class InvalidReceiptImageException(string message) : Exception(message);

/// <summary>
/// Duplicate lookup. In BillBox, implement this over your Receipts table
/// (unique index on Fingerprint, index on ImageSha256).
/// </summary>
public interface IReceiptDuplicateStore
{
    Task<bool> IsDuplicateAsync(string imageSha256, string? fingerprint, CancellationToken ct);

    /// <summary>Call after you have actually saved the receipt.</summary>
    Task RememberAsync(string imageSha256, string? fingerprint, CancellationToken ct);
}

/// <summary>Process-local store for the standalone service and tests. Not for production.</summary>
public sealed class InMemoryReceiptDuplicateStore : IReceiptDuplicateStore
{
    private readonly ConcurrentDictionary<string, byte> _seen = new();

    public Task<bool> IsDuplicateAsync(string imageSha256, string? fingerprint, CancellationToken ct) =>
        Task.FromResult(_seen.ContainsKey("img:" + imageSha256) || (fingerprint is not null && _seen.ContainsKey("fp:" + fingerprint)));

    public Task RememberAsync(string imageSha256, string? fingerprint, CancellationToken ct)
    {
        _seen.TryAdd("img:" + imageSha256, 0);
        if (fingerprint is not null) _seen.TryAdd("fp:" + fingerprint, 0);
        return Task.CompletedTask;
    }
}

/// <summary>
/// photo → vision model (with fallback) → normalize → match template → validate
/// → second opinion if uncertain → duplicate check → result with a status.
/// </summary>
public sealed class ReceiptScanService(
    VisionProviderChain chain,
    TemplateRegistry templates,
    ReceiptValidator validator,
    IReceiptDuplicateStore duplicates,
    IOptions<ReceiptScanOptions> options,
    ILogger<ReceiptScanService> logger,
    Learning.LearningService? learning = null)
{
    private readonly ReceiptScanOptions _opts = options.Value;

    public Task<ReceiptScanResult> ScanAsync(byte[] image, string mimeType, CancellationToken ct = default) =>
        ScanAsync(image, mimeType, null, ct);

    public async Task<ReceiptScanResult> ScanAsync(byte[] image, string mimeType, ScanSettings? settings, CancellationToken ct = default)
    {
        mimeType = mimeType.Trim().ToLowerInvariant();
        if (image.Length == 0) throw new InvalidReceiptImageException("Image is empty.");
        if (image.Length > _opts.MaxImageBytes)
            throw new InvalidReceiptImageException($"Image is {image.Length / 1024} KB; limit is {_opts.MaxImageBytes / 1024} KB. Resize on the device.");
        if (!_opts.EffectiveMimeTypes.Contains(mimeType))
            throw new InvalidReceiptImageException($"Unsupported image type {mimeType}. Allowed: {string.Join(", ", _opts.EffectiveMimeTypes)}.");

        var readMode = settings?.ReadMode ?? _opts.ReadMode;
        var wantBoxes = settings?.FieldBoxes ?? _opts.FieldBoxes;
        var rereads = settings?.FocusedRereads ?? _opts.FocusedRereads;
        var guidedMode = settings?.GuidedRead ?? _opts.GuidedRead;
        var secondOpinion = (settings?.SecondOpinion ?? _opts.SecondOpinionWhenUncertain) && settings?.OnlyProvider is null;
        var skip = chain.SkipAllExcept(settings?.OnlyProvider);

        var imageSha = ReceiptNormalizer.Sha256Hex(image);
        var userPrompt = ExtractionPrompt.BuildUser(readMode, wantBoxes);
        var request = new VisionRequest(image, mimeType, ExtractionPrompt.System, userPrompt);

        // 1. First read, generic prompt
        var first = await chain.ExtractAsync(request, skip, ct);
        var attempts = first.Attempts.ToList();
        var provider = first.Provider;
        var receipt = ReceiptNormalizer.Normalize(first.Receipt);
        var (template, matchedBy) = templates.Match(receipt);
        var issues = validator.Validate(receipt, template, matchedBy);

        // 2. Known shop → read again with its notes and the bills a person corrected before.
        //    The bill being read is never its own example (same photo is excluded).
        var examples = learning?.Examples(template.Id, _opts.LearnedExamples, excludeImageSha: imageSha) ?? Array.Empty<Learning.ReceiptSample>();
        if (receipt.IsReceipt && matchedBy != TemplateMatchKind.Fallback
            && (HasGuidance(template) || examples.Count > 0)
            && ShouldGuide(guidedMode, issues, examples))
        {
            var guided = request with { UserPrompt = ExtractionPrompt.WithTemplate(template, Learning.LearningService.PromptBlock(examples), userPrompt) };
            try
            {
                var second = await chain.ExtractAsync(guided, skip, ct);
                attempts.AddRange(second.Attempts);
                var r2 = ReceiptNormalizer.Normalize(second.Receipt);
                var (t2, m2) = templates.Match(r2);
                var i2 = validator.Validate(r2, t2, m2);
                if (Score(i2) <= Score(issues))
                {
                    (receipt, template, matchedBy, issues, provider) = (r2, t2, m2, i2, second.Provider);
                    issues.Add(new("TEMPLATE_GUIDED_READ", null, IssueSeverity.Info,
                        $"Re-read with the notes for {template.DisplayName}" +
                        (examples.Count > 0 ? $" and {examples.Count} checked bill(s) from this shop." : ".")));
                }
                request = guided; // a second opinion should get the same notes
            }
            catch (AllProvidersFailedException ex) { attempts.AddRange(ex.Attempts); }
        }

        // 3. Focused re-reads of key fields that failed a check or were read with low confidence
        if (rereads && receipt.IsReceipt)
        {
            var outcome = await FocusedRereadsAsync(image, mimeType, receipt, template, matchedBy, issues, skip, ct);
            attempts.AddRange(outcome.Attempts);
            if (outcome.Receipt is not null)
            {
                receipt = outcome.Receipt;
                (template, matchedBy) = templates.Match(receipt);
                issues = validator.Validate(receipt, template, matchedBy);
            }
            issues.AddRange(outcome.Notes);
        }

        // 4. Second opinion from a different model when the read is still shaky
        string? secondProvider = null;
        if (secondOpinion && receipt.IsReceipt && IsUncertain(receipt, issues))
        {
            try
            {
                var other = await chain.ExtractAsync(request, chain.SkipAllExcept(null, skip.Append(provider)), ct);
                attempts.AddRange(other.Attempts);
                secondProvider = other.Provider;
                CompareOpinions(receipt, ReceiptNormalizer.Normalize(other.Receipt), other.Provider, issues);
            }
            catch (AllProvidersFailedException ex)
            {
                attempts.AddRange(ex.Attempts);
                issues.Add(new("SECOND_OPINION_UNAVAILABLE", null, IssueSeverity.Info, "No other provider was available to double-check."));
            }
        }

        // 5. Duplicates
        var fingerprint = ReceiptNormalizer.Fingerprint(receipt);
        if (receipt.IsReceipt && settings?.SkipDuplicateCheck != true && await duplicates.IsDuplicateAsync(imageSha, fingerprint, ct))
            issues.Add(new("DUPLICATE", null, IssueSeverity.Error, "This bill (same PAN, bill number and date, or same photo) was already submitted."));

        var status = ReceiptValidator.Decide(issues);
        logger.LogInformation("Receipt scanned by {Provider}: {Status} via template {Template} ({MatchedBy}), {IssueCount} issues",
            provider, status, template.Id, matchedBy, issues.Count);

        var approxAd = ReceiptDates.EffectiveAdDate(receipt, out _)?.ToString("yyyy-MM-dd");

        return new ReceiptScanResult(status, template.Id, template.DisplayName, matchedBy, receipt, issues,
            imageSha, fingerprint, approxAd, provider, secondProvider, attempts);
    }

    private static bool ShouldGuide(GuidedReadMode mode, List<ValidationIssue> issues, IReadOnlyList<Learning.ReceiptSample> examples)
    {
        var hasProblems = issues.Any(i => i.Severity != IssueSeverity.Info);
        return mode switch
        {
            GuidedReadMode.Never => false,
            GuidedReadMode.Always => true,
            GuidedReadMode.OnIssues => hasProblems,
            // Auto: once this shop's bills have needed corrections, the first (generic) read can be
            // wrong without any rule noticing, so always use what was learned.
            _ => hasProblems || examples.Any(e => e.Corrections.Count > 0)
        };
    }

    private static bool HasGuidance(ReceiptTemplate t) =>
        !string.IsNullOrWhiteSpace(t.ExtractionHints) || t.Fields.Keys.Any(k => k.StartsWith("extra:", StringComparison.Ordinal));

    /// <summary>Lower is better: errors weigh more than warnings.</summary>
    private static int Score(IEnumerable<ValidationIssue> issues) =>
        issues.Sum(i => i.Severity switch { IssueSeverity.Error => 10, IssueSeverity.Warning => 1, _ => 0 });

    private sealed record RereadOutcome(ExtractedReceipt? Receipt, List<ValidationIssue> Notes, List<ProviderAttempt> Attempts);

    private static readonly string[] ReadingErrorCodes =
        { "MISSING_FIELD", "PATTERN_MISMATCH", "INVALID_PAN", "PAN_MISMATCH", "INVALID_DATE", "FUTURE_DATE", "TOTAL_MISMATCH", "OUT_OF_RANGE" };

    /// <summary>
    /// Re-reads key fields one by one. A new value is taken when it makes a failing check pass, or when the
    /// model is clearly surer of it (+0.1 confidence) without adding problems. Otherwise both readings go to review.
    /// </summary>
    private async Task<RereadOutcome> FocusedRereadsAsync(byte[] image, string mimeType, ExtractedReceipt receipt,
        ReceiptTemplate template, TemplateMatchKind matchedBy, List<ValidationIssue> issues, IReadOnlySet<string> skip, CancellationToken ct)
    {
        var notes = new List<ValidationIssue>();
        var requests = new List<RereadRequest>();
        foreach (var f in FieldRereader.Rereadable)
        {
            var current = ReceiptValidator.GetField(receipt, f);
            var failing = issues.Where(i => i.Severity == IssueSeverity.Error && i.Field == f && ReadingErrorCodes.Contains(i.Code)).ToList();
            var lowConfidence = ReceiptValidator.TryConfidence(receipt, f, out var c) && c < _opts.RereadBelowConfidence;
            var criticalMissing = current is null && ReceiptValidator.CriticalFields.Contains(f) && template.Fields.TryGetValue(f, out var rule) && rule.Required;
            if (failing.Count == 0 && !lowConfidence && !criticalMissing) continue;

            var reason = failing.Count > 0 ? string.Join(" ", failing.Select(i => i.Message))
                       : criticalMissing ? "it was not found but this bill should have it"
                       : $"the first reading was only {c:0.00} confident";
            receipt.FieldBoxes ??= new();
            requests.Add(new RereadRequest(f, current, reason, receipt.FieldBoxes.GetValueOrDefault(f)));
        }
        if (requests.Count == 0) return new(null, notes, new());

        var req = new VisionRequest(image, mimeType, FieldRereader.System, FieldRereader.BuildPrompt(requests.Take(4).ToList()));
        List<RereadAnswer> answers;
        IReadOnlyList<ProviderAttempt> attempts;
        try
        {
            (answers, _, attempts) = await chain.RunAsync(req, FieldRereader.Parse, skip, ct);
        }
        catch (AllProvidersFailedException ex)
        {
            notes.Add(new("REREAD_UNAVAILABLE", null, IssueSeverity.Info, "Could not re-read the uncertain fields."));
            return new(null, notes, ex.Attempts.ToList());
        }

        var current_ = receipt;
        var changed = false;
        foreach (var a in answers.Where(a => requests.Any(r => r.Field == a.Field)))
        {
            var before = ReceiptValidator.GetField(current_, a.Field);
            if (a.Value is null) { notes.Add(new("REREAD_UNREADABLE", a.Field, IssueSeverity.Info, $"{a.Field}: still unreadable on a second look.")); continue; }

            var candidate = FieldRereader.WithValue(current_, a.Field, a.Value);
            var after = ReceiptValidator.GetField(candidate, a.Field);
            if (string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
            {
                current_.FieldConfidence[ConfidenceKey(a.Field)] = Math.Max(a.Confidence, current_.FieldConfidence.GetValueOrDefault(ConfidenceKey(a.Field)));
                changed = true;   // confidence changed: the checks must run again
                notes.Add(new("REREAD_CONFIRMED", a.Field, IssueSeverity.Info, $"{a.Field}: a second look read the same value ({after ?? "empty"})."));
                continue;
            }

            var (t2, m2) = templates.Match(candidate);
            var errorsBefore = FieldProblems(validator.Validate(current_, template, matchedBy), a.Field);
            var errorsAfter = FieldProblems(validator.Validate(candidate, t2, m2), a.Field);
            ReceiptValidator.TryConfidence(current_, a.Field, out var oldConf);
            var fixesCheck = errorsAfter < errorsBefore;
            var surer = a.Confidence >= oldConf + 0.1 && errorsAfter <= errorsBefore;

            if (fixesCheck || surer)
            {
                candidate.FieldConfidence[ConfidenceKey(a.Field)] = a.Confidence;
                current_ = candidate; changed = true;
                notes.Add(new("REREAD_CHANGED", a.Field, fixesCheck ? IssueSeverity.Info : IssueSeverity.Warning,
                    $"{a.Field}: first read \"{before ?? "empty"}\", a closer look read \"{after}\"" +
                    (fixesCheck ? " and the checks now pass." : " with more confidence. Check it against the photo.") +
                    (string.IsNullOrWhiteSpace(a.Note) ? "" : $" ({a.Note})")));
            }
            else
            {
                notes.Add(new("REREAD_DISAGREES", a.Field, IssueSeverity.Warning,
                    $"{a.Field}: first read \"{before ?? "empty"}\", a closer look read \"{after ?? a.Value}\". Check it against the photo."));
            }
        }
        return new(changed ? current_ : null, notes, attempts.ToList());
    }

    private static string ConfidenceKey(string field) => field;

    private static int FieldProblems(IEnumerable<ValidationIssue> issues, string field) =>
        issues.Count(i => i.Severity == IssueSeverity.Error
                          && (i.Field == field || (i.Code == "TOTAL_MISMATCH" && field is "total" or "subtotal" or "vat")));

    private bool IsUncertain(ExtractedReceipt r, List<ValidationIssue> issues)
    {
        var lowConfidence = ReceiptValidator.CriticalFields.Any(f =>
            ReceiptValidator.TryConfidence(r, f, out var c) && c < _opts.UncertainBelowConfidence);

        // Errors on fields a different model might read differently (not e.g. NOT_A_RECEIPT).
        var readingError = issues.Any(i => i.Severity == IssueSeverity.Error && i.Code is
            "MISSING_FIELD" or "PATTERN_MISMATCH" or "INVALID_PAN" or "PAN_MISMATCH" or "INVALID_DATE" or "TOTAL_MISMATCH");

        return lowConfidence || readingError;
    }

    private static void CompareOpinions(ExtractedReceipt a, ExtractedReceipt b, string otherProvider, List<ValidationIssue> issues)
    {
        var disagreements = ReceiptValidator.CriticalFields
            .Select(f => (Field: f, A: ReceiptValidator.GetField(a, f), B: ReceiptValidator.GetField(b, f)))
            .Where(x => !string.Equals(x.A, x.B, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (disagreements.Count == 0)
        {
            // Two independent models read the same critical values: confidence warnings no longer apply to them.
            issues.RemoveAll(i => i.Code == "LOW_CONFIDENCE" && ReceiptValidator.CriticalFields.Contains(i.Field));
            issues.Add(new("SECOND_OPINION_AGREED", null, IssueSeverity.Info, $"{otherProvider} read the same PAN, bill number, date and total."));
            return;
        }

        foreach (var d in disagreements)
            issues.Add(new("PROVIDER_DISAGREEMENT", d.Field, IssueSeverity.Error,
                $"{d.Field}: first read '{d.A ?? "∅"}', {otherProvider} read '{d.B ?? "∅"}'."));
    }
}
