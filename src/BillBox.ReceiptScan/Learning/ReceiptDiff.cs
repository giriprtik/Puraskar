using System.Globalization;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;

namespace BillBox.ReceiptScan.Learning;

/// <summary>Field-by-field comparison of what the model read against what a person approved.</summary>
public static class ReceiptDiff
{
    /// <summary>Field groups used for accuracy stats. Line items and extra fields count as one group each.</summary>
    public static readonly string[] Groups =
    {
        "seller.name", "seller.address", "seller.pan", "seller.phones", "billNumber", "date", "documentType",
        "lineItems", "subtotal", "discount", "serviceCharge", "vat", "advance", "total", "warrantyMonths", "extraFields"
    };

    public static string GroupOf(string field) =>
        field.StartsWith("lineItems", StringComparison.Ordinal) ? "lineItems"
        : field.StartsWith("extra:", StringComparison.Ordinal) ? "extraFields"
        : field is "seller.nameNative" ? "seller.name"
        : field;

    public static List<FieldCorrection> Compare(ExtractedReceipt read, ExtractedReceipt correct)
    {
        var list = new List<FieldCorrection>();
        void Text(string field, string? a, string? b)
        {
            if (!string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase)) list.Add(new(field, a, b));
        }
        void Num(string field, decimal? a, decimal? b)
        {
            if (a != b) list.Add(new(field, Show(a), Show(b)));
        }

        Text("seller.name", read.Seller.Name, correct.Seller.Name);
        Text("seller.nameNative", read.Seller.NameNative, correct.Seller.NameNative);
        Text("seller.address", read.Seller.Address, correct.Seller.Address);
        Text("seller.pan", read.Seller.Pan, correct.Seller.Pan);
        Text("seller.phones", string.Join(", ", read.Seller.Phones.Order()), string.Join(", ", correct.Seller.Phones.Order()));
        Text("billNumber", read.BillNumber, correct.BillNumber);
        Text("date", read.DateBs ?? read.DateAd, correct.DateBs ?? correct.DateAd);
        Text("documentType", read.DocumentType, correct.DocumentType);

        var n = Math.Max(read.LineItems.Count, correct.LineItems.Count);
        if (read.LineItems.Count != correct.LineItems.Count)
            list.Add(new("lineItems.count", read.LineItems.Count.ToString(), correct.LineItems.Count.ToString()));
        for (var i = 0; i < Math.Min(read.LineItems.Count, correct.LineItems.Count); i++)
        {
            var (a, b) = (read.LineItems[i], correct.LineItems[i]);
            Text($"lineItems[{i}].description", a.Description, b.Description);
            Text($"lineItems[{i}].quantity", a.QuantityRaw ?? Show(a.Quantity), b.QuantityRaw ?? Show(b.Quantity));
            Num($"lineItems[{i}].rate", a.Rate, b.Rate);
            Num($"lineItems[{i}].amount", a.Amount, b.Amount);
        }
        for (var i = read.LineItems.Count; i < n; i++)
            list.Add(new($"lineItems[{i}]", null, Describe(correct.LineItems[i])));

        Num("subtotal", read.Subtotal, correct.Subtotal);
        Num("discount", read.Discount, correct.Discount);
        Num("serviceCharge", read.ServiceCharge, correct.ServiceCharge);
        Num("vat", read.Vat, correct.Vat);
        Num("advance", read.Advance, correct.Advance);
        Num("total", read.Total, correct.Total);
        if (read.WarrantyMonths != correct.WarrantyMonths)
            list.Add(new("warrantyMonths", read.WarrantyMonths?.ToString(), correct.WarrantyMonths?.ToString()));

        var keys = read.ExtraFields.Keys.Concat(correct.ExtraFields.Keys)
            .GroupBy(NepaliText.NameKey).Select(g => g.First());
        foreach (var k in keys)
        {
            string? Get(ExtractedReceipt r) => r.ExtraFields.FirstOrDefault(kv => NepaliText.NameKey(kv.Key) == NepaliText.NameKey(k)).Value;
            Text("extra:" + k, Get(read), Get(correct));
        }
        return list;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string? Show(decimal? d) => d?.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Describe(LineItem i) => $"{i.Description} × {i.QuantityRaw ?? Show(i.Quantity)} = {Show(i.Amount)}";
}
