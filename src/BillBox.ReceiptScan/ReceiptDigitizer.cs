using System.Text.RegularExpressions;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;
using BillBox.ReceiptScan.Templates;
using BillBox.ReceiptScan.Validation;

namespace BillBox.ReceiptScan;

/// <param name="LayoutSource">"template" (shop already known), "extracted" (read from this photo) or "none".</param>
public sealed record DigitizeResult(
    ReceiptScanResult Scan,
    ReceiptLayout? Layout,
    string LayoutSource,
    string? LayoutProvider,
    string? LayoutError,
    string? SampleId = null);

public sealed record RevalidateResult(
    ReceiptStatus Status,
    string TemplateId,
    string TemplateName,
    TemplateMatchKind MatchedBy,
    ExtractedReceipt Receipt,
    IReadOnlyList<ValidationIssue> Issues,
    string? Fingerprint,
    string? ApproxDateAd);

/// <summary>
/// Turns a photo into a digital receipt: fields (via <see cref="ReceiptScanService"/>) plus the shop's
/// printed layout (from its template, or read once from the photo and saved as a new template).
/// </summary>
public sealed partial class ReceiptDigitizer(
    ReceiptScanService scanner,
    VisionProviderChain chain,
    TemplateRegistry templates,
    ReceiptValidator validator,
    Learning.LearningService? learning = null)
{
    /// <summary>Scan + layout. With a learning service, the scan is also kept as a pending sample for review.</summary>
    public async Task<DigitizeResult> DigitizeAsync(byte[] image, string mimeType, bool forceLayout = false, CancellationToken ct = default)
    {
        var result = await DigitizeCoreAsync(image, mimeType, forceLayout, ct);
        if (learning is null) return result;
        var sample = learning.RecordScan(result.Scan, image, mimeType.Trim().ToLowerInvariant(), result.Layout, result.LayoutSource);
        return result with { SampleId = sample.Id };
    }

    private async Task<DigitizeResult> DigitizeCoreAsync(byte[] image, string mimeType, bool forceLayout, CancellationToken ct)
    {
        var scan = await scanner.ScanAsync(image, mimeType, ct);

        var template = templates.Find(scan.TemplateId);
        if (!forceLayout && template?.Layout is not null)
            return new(scan, template.Layout, "template", null, null);

        if (!scan.Receipt.IsReceipt)
            return new(scan, null, "none", null, null);

        try
        {
            var request = new VisionRequest(image, mimeType.Trim().ToLowerInvariant(), LayoutPrompt.System, LayoutPrompt.User);
            var (layout, provider, _) = await chain.RunAsync(request, ReceiptJson.ParseLayout, skip: null, ct);
            return new(scan, layout, "extracted", provider, null);
        }
        catch (AllProvidersFailedException ex)
        {
            return new(scan, null, "none", null, ex.Message);
        }
    }

    /// <summary>
    /// Re-runs template checks after a person corrected fields. Every edited field adds a
    /// MANUALLY_EDITED warning, so a hand-edited receipt can never come back as Verified.
    /// </summary>
    public RevalidateResult Revalidate(ExtractedReceipt edited, IEnumerable<string> editedFields)
    {
        var receipt = ReceiptNormalizer.Normalize(edited);
        var (template, kind) = templates.Match(receipt);
        var issues = validator.Validate(receipt, template, kind);

        // The model's confidence scores describe what it read, not what a person typed.
        var fields = editedFields.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToList();
        issues.RemoveAll(i => i.Code == "LOW_CONFIDENCE" && fields.Contains(i.Field ?? ""));
        foreach (var f in fields)
            issues.Add(new("MANUALLY_EDITED", f, IssueSeverity.Warning, $"{f} was changed by hand after scanning."));

        var approxAd = ReceiptDates.EffectiveAdDate(receipt, out _)?.ToString("yyyy-MM-dd");
        return new(ReceiptValidator.Decide(issues), template.Id, template.DisplayName, kind, receipt, issues,
            ReceiptNormalizer.Fingerprint(receipt), approxAd);
    }

    /// <summary>Builds a shop template from one scanned receipt + its layout and saves it.</summary>
    public ReceiptTemplate CreateTemplate(string? id, string? displayName, ExtractedReceipt receipt, ReceiptLayout layout, bool overwrite,
        string? extractionHints = null)
    {
        ReceiptNormalizer.Normalize(receipt);
        var pan = receipt.Seller.Pan;
        if (pan is null || !NinDigits().IsMatch(pan))
            throw new ArgumentException("A shop template needs the seller's 9-digit PAN. Correct the PAN first.");

        var name = receipt.Seller.Name ?? layout.Title ?? receipt.Seller.NameNative ?? pan;
        id = string.IsNullOrWhiteSpace(id) ? Slug(receipt.Seller.Name ?? "shop") + "-" + pan : id.Trim();

        if (!overwrite && templates.Find(id) is not null)
            throw new InvalidOperationException($"Template '{id}' already exists.");
        var samePan = templates.All.FirstOrDefault(t => t.Id != id && t.Match.Pans.Contains(pan));
        if (!overwrite && samePan is not null)
            throw new InvalidOperationException($"PAN {pan} is already matched by template '{samePan.Id}'.");

        var template = new ReceiptTemplate
        {
            Id = id,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            Match = new TemplateMatch
            {
                Pans = new() { pan },
                NameContainsAny = new[] { receipt.Seller.NameNative, receipt.Seller.Name, layout.Title }
                    .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).Distinct().ToList()
            },
            ExpectedDocumentType = receipt.DocumentType,
            Seller = new ExpectedSeller
            {
                Name = receipt.Seller.Name,
                Pan = pan,
                Address = receipt.Seller.Address ?? layout.Subtitle,
                Phones = layout.Phones.Concat(receipt.Seller.Phones).Distinct().ToList()
            },
            Fields = new()
            {
                ["seller.pan"] = new FieldRule { Required = true, Pattern = $"^{pan}$", MinConfidence = 0.8 },
                ["billNumber"] = new FieldRule { Required = true, Pattern = @"^[A-Za-z0-9/-]{1,20}$", MinConfidence = 0.8 },
                ["date"] = new FieldRule { Required = true, MinConfidence = 0.75 },
                ["total"] = new FieldRule { Required = true, Min = 1, MinConfidence = 0.8 }
            },
            Rules = new TemplateRules { WarrantyMonths = receipt.WarrantyMonths },
            ExtractionHints = string.IsNullOrWhiteSpace(extractionHints) ? SuggestHints(receipt) : extractionHints.Trim(),
            Layout = layout
        };
        // Labels seen on this bill become expected (optional) fields, so a re-read knows to look for them.
        foreach (var label in receipt.ExtraFields.Keys)
            template.Fields.TryAdd("extra:" + label, new FieldRule());

        templates.Save(template);
        return template;
    }

    /// <summary>Reading notes learned from one correctly digitised bill. The person can edit them before saving.</summary>
    public static string SuggestHints(ExtractedReceipt r)
    {
        var notes = new List<string>();
        if (r.DateAd is not null)
            notes.Add($"The bill date is Gregorian (AD), written day first like \"{r.DateRaw ?? r.DateAd}\"; return it in dateAd, dateCalendar \"AD\".");
        else if (r.DateBs is not null)
            notes.Add($"The bill date is Bikram Sambat (BS), written like \"{r.DateRaw ?? r.DateBs}\"; return it in dateBs, dateCalendar \"BS\".");
        if (r.Subtotal is not null)
            notes.Add("The first total row is the items subtotal; the last total row is the final payable total.");
        if (r.ServiceCharge is not null) notes.Add("There is a service charge row.");
        if (r.Vat is not null) notes.Add("VAT is charged in its own row.");
        foreach (var a in r.Anomalies.Where(a => a.Note?.Contains("label", StringComparison.OrdinalIgnoreCase) == true
                                              || a.Note?.Contains("relabel", StringComparison.OrdinalIgnoreCase) == true))
            notes.Add($"Seen before: {a.Note}");
        if (r.ExtraFields.Count > 0)
            notes.Add("Handwritten header fields: " + string.Join(", ", r.ExtraFields.Keys) + ".");
        return string.Join("\n", notes);
    }

    private static string Slug(string s)
    {
        var slug = NonSlug().Replace(s.ToLowerInvariant(), "-").Trim('-');
        return slug.Length == 0 ? "shop" : slug.Length > 40 ? slug[..40].Trim('-') : slug;
    }

    [GeneratedRegex(@"^\d{9}$")] private static partial Regex NinDigits();
    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex NonSlug();
}
