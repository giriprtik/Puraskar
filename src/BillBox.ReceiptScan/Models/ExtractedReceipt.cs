using System.Text.Json.Serialization;
using BillBox.ReceiptScan.Normalization;

namespace BillBox.ReceiptScan.Models;

/// <summary>
/// What the vision model reads off the receipt. Shape is shared by every provider,
/// so templates and validation never care which model produced it.
/// </summary>
public sealed class ExtractedReceipt
{
    /// <summary>tax_invoice | abbreviated_tax_invoice | cash_memo | guarantee_card | estimate | other</summary>
    public string? DocumentType { get; set; }

    /// <summary>
    /// Everything legible on the bill, line by line, as written. The model writes this first and
    /// then fills the fields from it ("read, then extract"). Shown to reviewers; never used for training targets.
    /// </summary>
    public string? Transcription { get; set; }

    /// <summary>
    /// Where key fields are on the photo: [ymin, xmin, ymax, xmax] scaled 0–1000.
    /// Used to highlight fields for reviewers and to point focused re-reads at the right spot.
    /// </summary>
    public Dictionary<string, List<double>>? FieldBoxes { get; set; }

    public SellerInfo Seller { get; set; } = new();

    public string? BillNumber { get; set; }

    /// <summary>The bill date exactly as written, e.g. "17-04-13" or "२०८३/८/१८".</summary>
    public string? DateRaw { get; set; }

    /// <summary>Model's guess: "BS" or "AD". The server decides from the year; this only breaks ties for 2-digit years.</summary>
    public string? DateCalendar { get; set; }

    /// <summary>Bikram Sambat date, canonical YYYY/MM/DD after normalization. Null for AD bills.</summary>
    public string? DateBs { get; set; }

    /// <summary>Gregorian date, canonical YYYY-MM-DD after normalization. Null for BS bills. Never converted from BS.</summary>
    public string? DateAd { get; set; }

    public List<LineItem> LineItems { get; set; } = new();

    /// <summary>Total of the item rows, before charges (often printed as "Total" or "Sub Total").</summary>
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Subtotal { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Discount { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? ServiceCharge { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Vat { get; set; }

    /// <summary>Amount already paid, deducted from the grand total.</summary>
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Advance { get; set; }

    /// <summary>Final payable amount ("G. Total", "Grand Total", "जम्मा").</summary>
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Total { get; set; }

    [JsonConverter(typeof(LenientIntConverter))] public int? WarrantyMonths { get; set; }

    /// <summary>
    /// Other labelled fields filled in by hand, keyed by the printed label
    /// (e.g. "Name", "Nationality", "Arr.Date", "Room No").
    /// </summary>
    public Dictionary<string, string?> ExtraFields { get; set; } = new();

    /// <summary>Struck-through / overwritten values the model noticed (e.g. "200" crossed out, "150" written).</summary>
    public List<Anomaly> Anomalies { get; set; } = new();

    /// <summary>0..1 per field path: seller.name, seller.pan, billNumber, date, total.</summary>
    public Dictionary<string, double> FieldConfidence { get; set; } = new();

    public bool IsReceipt { get; set; } = true;
    public bool IsLegible { get; set; } = true;
}

public sealed class SellerInfo
{
    public string? Name { get; set; }
    public string? NameNative { get; set; }
    public string? Address { get; set; }
    public string? Pan { get; set; }
    public List<string> Phones { get; set; } = new();
}

public sealed class LineItem
{
    public string? Description { get; set; }
    /// <summary>Quantity exactly as written, e.g. "2 pic" or "2.5+1.5".</summary>
    public string? QuantityRaw { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Quantity { get; set; }
    public string? Unit { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Rate { get; set; }
    [JsonConverter(typeof(LenientDecimalConverter))] public decimal? Amount { get; set; }
}

public sealed class Anomaly
{
    public string? Field { get; set; }
    public string? Note { get; set; }
}
