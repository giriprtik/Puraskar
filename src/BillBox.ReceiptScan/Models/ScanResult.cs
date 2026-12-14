using System.Text.Json.Serialization;

namespace BillBox.ReceiptScan.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReceiptStatus
{
    /// <summary>All template checks passed. Safe to save without a human.</summary>
    Verified,
    /// <summary>Readable, but something needs a human look (low confidence, overwritten value, sum mismatch...).</summary>
    NeedsReview,
    /// <summary>Not a receipt, or a duplicate of one already stored.</summary>
    Rejected
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IssueSeverity { Info, Warning, Error }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TemplateMatchKind { Pan, SellerName, Fallback }

public sealed record ValidationIssue(string Code, string? Field, IssueSeverity Severity, string Message);

public sealed record ProviderAttempt(string Provider, bool Success, string? Error, long ElapsedMs);

public sealed record ReceiptScanResult(
    ReceiptStatus Status,
    string TemplateId,
    string TemplateName,
    TemplateMatchKind MatchedBy,
    ExtractedReceipt Receipt,
    IReadOnlyList<ValidationIssue> Issues,
    string ImageSha256,
    string? Fingerprint,
    string? ApproxDateAd,
    string Provider,
    string? SecondOpinionProvider,
    IReadOnlyList<ProviderAttempt> Attempts);
