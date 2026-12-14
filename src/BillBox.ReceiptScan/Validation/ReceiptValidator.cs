using System.Globalization;
using System.Text.RegularExpressions;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;
using BillBox.ReceiptScan.Templates;

namespace BillBox.ReceiptScan.Validation;

public sealed partial class ReceiptValidator(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public static readonly string[] CriticalFields = { "seller.pan", "billNumber", "date", "total" };

    public List<ValidationIssue> Validate(ExtractedReceipt r, ReceiptTemplate t, TemplateMatchKind matchedBy)
    {
        var issues = new List<ValidationIssue>();

        if (!r.IsReceipt)
        {
            issues.Add(Error("NOT_A_RECEIPT", null, "The image does not look like a bill or receipt."));
            return issues;
        }
        if (!r.IsLegible) issues.Add(Error("ILLEGIBLE", null, "Key values could not be read. Ask for a clearer photo."));

        if (matchedBy == TemplateMatchKind.Fallback)
            issues.Add(Info("UNKNOWN_SELLER", "seller.pan", "No template for this seller; generic Nepali bill rules applied."));

        CheckFieldRules(r, t, issues);
        CheckPan(r, t, matchedBy, issues);
        CheckDate(r, t, issues);
        CheckTotals(r, t, issues);

        if (t.ExpectedDocumentType is { } expectedType && r.DocumentType is { } type && type != expectedType)
            issues.Add(Warn("DOCUMENT_TYPE_MISMATCH", "documentType", $"Expected {expectedType}, model saw {type}."));

        if (t.Rules.WarrantyMonths is { } wm && r.WarrantyMonths is { } rm && wm != rm)
            issues.Add(Warn("WARRANTY_MISMATCH", "warrantyMonths", $"This shop's cards say {wm} months, read {rm}."));

        if (!t.Rules.AllowAnomalies)
            foreach (var a in r.Anomalies)
                issues.Add(Warn("OVERWRITTEN_VALUE", a.Field, a.Note ?? "A value was corrected by hand."));

        return issues;
    }

    public static ReceiptStatus Decide(IEnumerable<ValidationIssue> issues)
    {
        var list = issues.ToList();
        if (list.Any(i => i.Code is "NOT_A_RECEIPT" or "DUPLICATE")) return ReceiptStatus.Rejected;
        return list.Any(i => i.Severity != IssueSeverity.Info) ? ReceiptStatus.NeedsReview : ReceiptStatus.Verified;
    }

    /// <summary>Single place that maps a template field key to the extracted value.</summary>
    public static string? GetField(ExtractedReceipt r, string field) => field switch
    {
        _ when field.StartsWith("extra:", StringComparison.Ordinal) => GetExtra(r, field[6..]),
        "date" => r.DateBs ?? r.DateAd,
        "seller.name" => r.Seller.Name ?? r.Seller.NameNative,
        "seller.nameNative" => r.Seller.NameNative,
        "seller.pan" => r.Seller.Pan,
        "seller.address" => r.Seller.Address,
        "billNumber" => r.BillNumber,
        "dateBs" => r.DateBs,
        "dateAd" => r.DateAd,
        "documentType" => r.DocumentType,
        "total" => r.Total?.ToString(CultureInfo.InvariantCulture),
        "subtotal" => r.Subtotal?.ToString(CultureInfo.InvariantCulture),
        "vat" => r.Vat?.ToString(CultureInfo.InvariantCulture),
        "serviceCharge" => r.ServiceCharge?.ToString(CultureInfo.InvariantCulture),
        "discount" => r.Discount?.ToString(CultureInfo.InvariantCulture),
        "advance" => r.Advance?.ToString(CultureInfo.InvariantCulture),
        "warrantyMonths" => r.WarrantyMonths?.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Unknown template field '{field}'.")
    };

    /// <summary>Extra fields match by label ignoring case, spaces and punctuation ("Arr.Date" = "Arr Date").</summary>
    private static string? GetExtra(ExtractedReceipt r, string label)
    {
        var key = NepaliText.NameKey(label);
        return r.ExtraFields.FirstOrDefault(kv => NepaliText.NameKey(kv.Key) == key).Value;
    }

    /// <summary>"date" used to be "dateBs"; accept either key from the model.</summary>
    public static bool TryConfidence(ExtractedReceipt r, string field, out double c) =>
        r.FieldConfidence.TryGetValue(field, out c)
        || (field is "date" or "dateBs" or "dateAd" && (r.FieldConfidence.TryGetValue("date", out c) || r.FieldConfidence.TryGetValue("dateBs", out c)));

    private static void CheckFieldRules(ExtractedReceipt r, ReceiptTemplate t, List<ValidationIssue> issues)
    {
        foreach (var (field, rule) in t.Fields)
        {
            var value = GetField(r, field);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (rule.Required) issues.Add(Error("MISSING_FIELD", field, $"{field} is required but was not found."));
                continue;
            }

            if (rule.Pattern is not null && !Regex.IsMatch(value, rule.Pattern))
                issues.Add(Error("PATTERN_MISMATCH", field, $"{field} '{value}' does not match {rule.Pattern}."));

            if ((rule.Min is not null || rule.Max is not null)
                && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
            {
                if (n < rule.Min) issues.Add(Error("OUT_OF_RANGE", field, $"{field} {n} is below {rule.Min}."));
                if (n > rule.Max) issues.Add(Error("OUT_OF_RANGE", field, $"{field} {n} is above {rule.Max}."));
            }

            if (rule.MinConfidence > 0 && TryConfidence(r, field, out var c) && c < rule.MinConfidence)
                issues.Add(Warn("LOW_CONFIDENCE", field, $"Model confidence {c:0.00} for {field} is below {rule.MinConfidence:0.00}."));
        }
    }

    private static void CheckPan(ExtractedReceipt r, ReceiptTemplate t, TemplateMatchKind matchedBy, List<ValidationIssue> issues)
    {
        var pan = r.Seller.Pan;
        if (pan is null) return;
        if (!PanRegex().IsMatch(pan))
            issues.Add(Error("INVALID_PAN", "seller.pan", $"PAN '{pan}' is not 9 digits."));
        else if (matchedBy == TemplateMatchKind.SellerName && t.Seller?.Pan is { } expected && pan != expected)
            issues.Add(Error("PAN_MISMATCH", "seller.pan", $"Seller looks like {t.DisplayName} (PAN {expected}) but the bill shows {pan}."));
    }

    private void CheckDate(ExtractedReceipt r, ReceiptTemplate t, List<ValidationIssue> issues)
    {
        if (r.DateBs is null && r.DateAd is null)
        {
            // Normalizer clears dates it can't parse; if the model saw something, say so.
            if (!string.IsNullOrWhiteSpace(r.DateRaw))
                issues.Add(Error("INVALID_DATE", "date", $"Could not understand the date '{r.DateRaw}'."));
            return;
        }

        var ad = ReceiptDates.EffectiveAdDate(r, out var approximate);
        if (ad is not { } date) { issues.Add(Error("INVALID_DATE", "date", $"'{r.DateBs ?? r.DateAd}' is not a valid date.")); return; }

        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var tol = approximate ? BsDate.ApproximationToleranceDays : 0;
        var shown = r.DateBs is not null ? $"{r.DateBs} BS (≈{date:yyyy-MM-dd})" : $"{r.DateAd} AD";

        if (t.Rules.RejectFutureDates && date > today.AddDays(tol))
            issues.Add(Error("FUTURE_DATE", "date", $"{shown} is in the future."));

        if (t.Rules.MaxAgeDays > 0 && date < today.AddDays(-(t.Rules.MaxAgeDays + tol)))
            issues.Add(Error("STALE_RECEIPT", "date", $"{shown} is older than {t.Rules.MaxAgeDays} days."));
    }

    /// <summary>
    /// rows → subtotal (if printed) → subtotal − discount + service charge + VAT − advance = total.
    /// With no subtotal and no charges, the rows must add up to the total directly.
    /// </summary>
    private static void CheckTotals(ExtractedReceipt r, ReceiptTemplate t, List<ValidationIssue> issues)
    {
        var tol = t.Rules.TotalTolerance;
        var hasCharges = r.Discount is not null || r.ServiceCharge is not null || r.Vat is not null || r.Advance is not null;

        decimal? rowSum = null;
        if (r.LineItems.Count > 0)
        {
            if (r.LineItems.Any(i => i.Amount is null))
                issues.Add(Warn("LINE_AMOUNT_MISSING", "lineItems", "Some rows have no amount; could not check the sum."));
            else
                rowSum = r.LineItems.Sum(i => i.Amount!.Value);
        }

        if (t.Rules.LineItemsMustSumToTotal && rowSum is { } sum)
        {
            if (r.Subtotal is { } sub && Math.Abs(sum - sub) > tol)
                issues.Add(Error("TOTAL_MISMATCH", "subtotal", $"Rows add up to {sum} but the subtotal says {sub}."));
            else if (r.Subtotal is null && !hasCharges && r.Total is { } tot && Math.Abs(sum - tot) > tol)
                issues.Add(Error("TOTAL_MISMATCH", "total", $"Rows add up to {sum} but the total says {tot}."));
        }

        var basis = r.Subtotal ?? rowSum;
        if (hasCharges && basis is { } b && r.Total is { } total)
        {
            var expected = b - (r.Discount ?? 0) + (r.ServiceCharge ?? 0) + (r.Vat ?? 0) - (r.Advance ?? 0);
            if (Math.Abs(expected - total) > tol)
            {
                var parts = new List<string> { $"{b}" };
                if (r.Discount is { } d) parts.Add($"− discount {d}");
                if (r.ServiceCharge is { } sc) parts.Add($"+ service {sc}");
                if (r.Vat is { } v) parts.Add($"+ VAT {v}");
                if (r.Advance is { } a) parts.Add($"− advance {a}");
                issues.Add(Error("TOTAL_MISMATCH", "total", $"{string.Join(" ", parts)} = {expected}, but the total says {total}."));
            }
        }
    }

    private static ValidationIssue Error(string code, string? field, string msg) => new(code, field, IssueSeverity.Error, msg);
    private static ValidationIssue Warn(string code, string? field, string msg) => new(code, field, IssueSeverity.Warning, msg);
    private static ValidationIssue Info(string code, string? field, string msg) => new(code, field, IssueSeverity.Info, msg);

    [GeneratedRegex(@"^\d{9}$")]
    private static partial Regex PanRegex();
}
