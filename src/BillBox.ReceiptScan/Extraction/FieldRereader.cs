using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BillBox.ReceiptScan.Models;
using BillBox.ReceiptScan.Normalization;

namespace BillBox.ReceiptScan.Extraction;

/// <summary>A key field to read again on its own, with why and where.</summary>
public sealed record RereadRequest(string Field, string? FirstReading, string Reason, List<double>? Box);

public sealed record RereadAnswer(string Field, string? Value, double Confidence, string? Note);

/// <summary>
/// Focused re-reads: instead of re-reading the whole bill, ask the model to look again at one or a few
/// key values (PAN, bill no., date, totals), at the spot where it said they are, character by character.
/// </summary>
public static class FieldRereader
{
    public static readonly string[] Rereadable = { "seller.pan", "billNumber", "date", "total", "subtotal", "vat" };

    public const string System = """
You double-check single values on a photo of a bill from Nepal. Bills are often crumpled carbon copies with
handwritten values; Devanagari digits (० १ २ ३ ४ ५ ६ ७ ८ ९) are common. Look only at the place on the image you are
asked about and read it again slowly, character by character. Do not guess: if a character is unreadable, say so
with a low confidence. Return ONLY one JSON object.
""";

    private static readonly Dictionary<string, string> HowToRead = new()
    {
        ["seller.pan"] = "the seller's 9-digit PAN/VAT number (\"PAN No.\", \"प्यान नं.\"), often one digit per printed box: read the boxes left to right and return exactly the digits",
        ["billNumber"] = "the bill/invoice number (\"Bill No\", \"बि.नं.\"), often stamped in red: return only the number",
        ["date"] = "the main bill date (\"Date\", \"मिति\"): return it exactly as written, e.g. 17-04-13 or 2083/8/18",
        ["total"] = "the final payable amount (\"G. Total\", \"Grand Total\", \"जम्मा\"): return digits only, no commas or currency",
        ["subtotal"] = "the items subtotal row (the total before charges): return digits only",
        ["vat"] = "the VAT amount: return digits only",
    };

    public static string BuildPrompt(IReadOnlyList<RereadRequest> requests)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A first reading of this bill may be wrong in the fields below. Look at each one again on the image.");
        sb.AppendLine("Positions are [ymin, xmin, ymax, xmax] scaled 0-1000 of the image height and width.");
        sb.AppendLine();
        foreach (var r in requests)
        {
            sb.Append($"- \"{r.Field}\": {HowToRead.GetValueOrDefault(r.Field, r.Field)}. ");
            sb.Append($"First reading: {(r.FirstReading is null ? "nothing found" : $"\"{r.FirstReading}\"")}. ");
            sb.Append($"Why it is being checked: {r.Reason}.");
            if (r.Box is { Count: 4 } b)
                sb.Append($" It should be around [{string.Join(", ", b.Select(v => v.ToString("0", CultureInfo.InvariantCulture)))}].");
            sb.AppendLine();
        }
        sb.AppendLine();
        sb.AppendLine("Convert Devanagari digits to ASCII digits. Return JSON with exactly this shape:");
        sb.AppendLine("{ \"fields\": { \"<field name>\": { \"value\": \"string or null\", \"confidence\": 0.0, \"note\": \"what you saw, one short sentence\" } } }");
        return sb.ToString();
    }

    public static List<RereadAnswer> Parse(string reply)
    {
        var json = ReceiptJson.ExtractJsonObject(reply) ?? throw new JsonException("Re-read reply contained no JSON object.");
        var fields = JsonNode.Parse(json)?["fields"]?.AsObject() ?? throw new JsonException("Re-read reply has no \"fields\".");
        var list = new List<RereadAnswer>();
        foreach (var (name, node) in fields)
        {
            if (node is null || !Rereadable.Contains(name)) continue;
            var value = node["value"] switch
            {
                null => null,
                JsonValue v when v.TryGetValue<string>(out var str) => str,
                JsonValue v => v.ToJsonString(),
                _ => null
            };
            double conf = 0;
            if (node["confidence"] is JsonValue c && !c.TryGetValue(out conf) && c.TryGetValue<string>(out var cs))
                double.TryParse(cs, NumberStyles.Float, CultureInfo.InvariantCulture, out conf);
            list.Add(new RereadAnswer(name, string.IsNullOrWhiteSpace(value) || value == "null" ? null : value.Trim(),
                Math.Clamp(conf, 0, 1), node["note"]?.ToString()));
        }
        return list;
    }

    /// <summary>A copy of the receipt with one key field replaced by a re-read value (normalized like any read).</summary>
    public static ExtractedReceipt WithValue(ExtractedReceipt r, string field, string value)
    {
        var copy = JsonSerializer.Deserialize<ExtractedReceipt>(JsonSerializer.Serialize(r, ReceiptJson.Options), ReceiptJson.Options)!;
        switch (field)
        {
            case "seller.pan": copy.Seller.Pan = value; break;
            case "billNumber": copy.BillNumber = value; break;
            case "date": copy.DateRaw = value; copy.DateBs = null; copy.DateAd = null; break;
            case "total": copy.Total = NepaliText.ParseAmount(value); break;
            case "subtotal": copy.Subtotal = NepaliText.ParseAmount(value); break;
            case "vat": copy.Vat = NepaliText.ParseAmount(value); break;
        }
        return ReceiptNormalizer.Normalize(copy);
    }
}
