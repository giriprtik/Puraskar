using System.Text.Json.Serialization;
using BillBox.ReceiptScan.Models;

namespace BillBox.ReceiptScan.Learning;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SampleStatus { Pending, Approved, Rejected }

/// <summary>One field the model got wrong, as found when a person approved the bill.</summary>
public sealed record FieldCorrection(string Field, string? Read, string? Correct);

/// <summary>
/// A scanned bill kept for review and learning: the photo, what the model read and,
/// once a person approves it, the corrected values and the list of corrections.
/// </summary>
public sealed class ReceiptSample
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public SampleStatus Status { get; set; } = SampleStatus.Pending;

    public string ImageSha256 { get; set; } = "";
    public string MimeType { get; set; } = "image/jpeg";

    public string? Provider { get; set; }
    public string? SecondOpinionProvider { get; set; }

    /// <summary>What the model read (after normalization). Never changed after the scan.</summary>
    public ExtractedReceipt ModelRead { get; set; } = new();

    /// <summary>What a person approved. Null until approved.</summary>
    public ExtractedReceipt? Corrected { get; set; }

    public List<FieldCorrection> Corrections { get; set; } = new();

    public string TemplateId { get; set; } = "";
    public TemplateMatchKind MatchedBy { get; set; }
    public ReceiptStatus ScanStatus { get; set; }
    public List<ValidationIssue> ScanIssues { get; set; } = new();

    public ReceiptLayout? Layout { get; set; }
    public string? LayoutSource { get; set; }

    public string? ReviewNote { get; set; }
}

/// <summary>List row for the review queue (no full receipts).</summary>
public sealed record SampleSummary(
    string Id, DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt, SampleStatus Status,
    string TemplateId, string? Shop, string? BillNumber, string? Date, decimal? Total,
    ReceiptStatus ScanStatus, int Corrections)
{
    public static SampleSummary From(ReceiptSample s)
    {
        var r = s.Corrected ?? s.ModelRead;
        return new(s.Id, s.CreatedAt, s.ReviewedAt, s.Status, s.TemplateId,
            r.Seller.Name ?? r.Seller.NameNative, r.BillNumber, r.DateBs ?? r.DateAd, r.Total,
            s.ScanStatus, s.Corrections.Count);
    }
}
