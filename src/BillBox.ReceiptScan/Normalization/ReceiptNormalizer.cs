using System.Security.Cryptography;
using System.Text;
using BillBox.ReceiptScan.Models;

namespace BillBox.ReceiptScan.Normalization;

public static partial class ReceiptNormalizer
{
    /// <summary>
    /// Never trust the model to have converted digits or formatted dates: do it here.
    /// Mutates and returns the same instance.
    /// </summary>
    public static ExtractedReceipt Normalize(ExtractedReceipt r)
    {
        r.Seller ??= new SellerInfo();
        r.LineItems ??= new();
        r.Anomalies ??= new();
        r.FieldConfidence ??= new();

        r.Seller.Pan = NepaliText.DigitsOnly(r.Seller.Pan);
        r.Seller.Name = r.Seller.Name?.Trim();
        r.Seller.NameNative = r.Seller.NameNative?.Trim();
        r.Seller.Address = r.Seller.Address?.Trim();
        r.Seller.Phones = (r.Seller.Phones ?? new())
            .Select(NepaliText.DigitsOnly).Where(p => p is not null).Select(p => p!).Distinct().ToList();

        if (r.BillNumber is not null)
            r.BillNumber = NepaliText.ToAsciiDigits(r.BillNumber).Trim().TrimStart('#').Trim();

        r.ExtraFields = (r.ExtraFields ?? new())
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .GroupBy(kv => kv.Key.Trim().TrimEnd(':', '.', ' ').Trim())
            .ToDictionary(g => g.Key, g => (string?)g.First().Value!.Trim());

        foreach (var item in r.LineItems)
            if (item.Quantity is null && item.QuantityRaw is { } q && SimpleNumber().IsMatch(NepaliText.ToAsciiDigits(q).Trim()))
                item.Quantity = NepaliText.ParseAmount(q);

        r.Transcription = string.IsNullOrWhiteSpace(r.Transcription) ? null : r.Transcription.Trim();
        r.FieldBoxes = NormalizeBoxes(r.FieldBoxes);

        // Keep what the model read before deciding BS vs AD, so a bad parse is still visible.
        var anyDate = r.DateBs ?? r.DateAd;
        if (r.DateRaw is null && anyDate is not null) r.DateRaw = anyDate;
        ReceiptDates.Normalize(r);

        r.DocumentType = r.DocumentType?.Trim().ToLowerInvariant();
        r.LineItems.RemoveAll(i => string.IsNullOrWhiteSpace(i.Description) && i.Amount is null);
        return r;
    }

    private static readonly Dictionary<string, string> BoxAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pan"] = "seller.pan", ["seller.pan"] = "seller.pan", ["billNumber"] = "billNumber", ["billNo"] = "billNumber",
        ["date"] = "date", ["dateBs"] = "date", ["dateAd"] = "date", ["total"] = "total", ["subtotal"] = "subtotal", ["vat"] = "vat"
    };

    /// <summary>Keeps boxes that are [ymin, xmin, ymax, xmax] within 0–1000 and not empty; unifies key names.</summary>
    private static Dictionary<string, List<double>>? NormalizeBoxes(Dictionary<string, List<double>>? boxes)
    {
        if (boxes is null) return null;
        var clean = new Dictionary<string, List<double>>();
        foreach (var (key, b) in boxes)
        {
            if (!BoxAliases.TryGetValue(key.Trim(), out var name) || b is not { Count: 4 }) continue;
            if (b.Any(v => v < 0 || v > 1000) || b[2] <= b[0] || b[3] <= b[1]) continue;
            clean.TryAdd(name, b.Select(v => Math.Round(v)).ToList());
        }
        return clean.Count == 0 ? null : clean;
    }

    /// <summary>
    /// Same seller PAN + bill number + date = same bill, whatever photo it came from.
    /// Store this with a unique index.
    /// </summary>
    public static string? Fingerprint(ExtractedReceipt r)
    {
        var date = r.DateBs ?? r.DateAd;
        if (r.Seller.Pan is null || string.IsNullOrWhiteSpace(r.BillNumber) || date is null) return null;
        return Sha256Hex(Encoding.UTF8.GetBytes($"{r.Seller.Pan}|{r.BillNumber.ToUpperInvariant()}|{date}"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d+(\.\d+)?$")]
    private static partial System.Text.RegularExpressions.Regex SimpleNumber();

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
