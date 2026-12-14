using BillBox.ReceiptScan.Templates;

namespace BillBox.ReceiptScan.Extraction;

public static class ExtractionPrompt
{
    public const string System = """
You are a document-extraction engine for bills and receipts from Nepal: shops, hotels, restaurants, pharmacies.
Inputs are phone photos or scans of paper bills. The printed form may be in English or Nepali (Devanagari);
the values are usually handwritten. Return ONLY one JSON object, no prose.

Reading rules:
1. Read what is written. Never invent values. Use null when a value is missing or unreadable.
2. Convert Devanagari digits (० १ २ ३ ४ ५ ६ ७ ८ ९) to ASCII digits in numbers and IDs.
   Amounts may be written "4,800.-", "20,185-", "1150/-" or "६,०३०.००": return plain numbers (4800, 20185, 1150, 6030).
3. seller.pan: the 9-digit PAN/VAT number ("PAN No.", "प्यान नं.", "पान नं.", "स्थायी लेखा नं."), often printed or in boxes. Digits only.
4. billNumber: the bill/invoice number ("Bill No", "बि.नं.", "Invoice No."), often stamped in red. Value only.
5. Dates. dateRaw = the bill date EXACTLY as written (e.g. "17-04-13", "2083/8/18").
   dateCalendar = "AD" if Gregorian, "BS" if Bikram Sambat (BS years look like 2080-2090; AD like 2013-2030).
   If BS, also give dateBs as YYYY/MM/DD. If AD, give dateAd as YYYY-MM-DD. Nepal writes AD dates DAY first
   (17-04-13 = 17 April 2013). Expand 2-digit years to 20yy. Never convert between BS and AD.
   Use the main bill/invoice date; put other dates (arrival, departure, expiry) in extraFields.
6. lineItems: one per filled row. description as written (do not translate or fix spelling).
   quantityRaw = quantity exactly as written ("6", "2 pic", "2.5+1.5"); quantity = a number only if it is a single
   plain number, else null; unit if written. rate and amount as numbers. An amount in another currency
   (e.g. "$102" in the description) stays in the description; amount is the NPR figure in the amount column.
7. Totals: the bottom section varies. Map each filled row:
   subtotal = total of the item rows before charges (often labelled "Total" or "Sub Total" when a grand total follows);
   discount; serviceCharge ("10% Service Charge"); vat ("13% VAT"); advance (amount already paid, deducted);
   total = the FINAL payable amount ("G. Total", "Grand Total", "Net Total", "जम्मा"). If only one total exists, it is total.
   Read the totals as written; do NOT compute them yourself. Leave empty rows null.
8. If a printed label is crossed out and a different one written by hand (e.g. "Advance" struck through and "13% VAT"
   written), file the amount under the HANDWRITTEN meaning and add an anomaly describing it.
   If a value is struck through or overwritten, report the final value and add an anomaly
   (e.g. {"field":"lineItems[0].amount","note":"200 struck through, 150 written"}).
9. extraFields: every other printed label that has a handwritten value, keyed by the label as printed without
   trailing dots/colons (e.g. "Name", "Nationality", "Arr.Date", "Dep.Date", "Pax", "Room No", "Table No", "Vehicle No").
   Skip "In Words" and signature lines.
10. fieldConfidence: 0 to 1 for exactly these keys: "seller.name", "seller.pan", "billNumber", "date", "total".
11. isReceipt=false if the image is not a bill, receipt, invoice or guarantee card.
    isLegible=false if the PAN, bill number, date and total cannot be read at all.
12. documentType: one of "tax_invoice", "abbreviated_tax_invoice", "cash_memo", "guarantee_card", "hotel_bill",
    "restaurant_bill", "estimate", "other".
13. seller.name: the business name in Latin script if printed anywhere; seller.nameNative: the name exactly as printed
    in Devanagari, else null. seller.address and seller.phones as printed.
14. warrantyMonths: warranty/guarantee period in months if printed ("ग्यारेन्टी अवधि"), else null.
15. If the JSON shape has "transcription": fill it FIRST, before any other field. Copy every legible line of the bill,
    top to bottom, exactly as written (printed and handwritten, Devanagari or English), one line per line, separating
    columns with " | ". Mark unreadable parts with [?]. Then fill the other fields from what you transcribed and the image.
16. If the JSON shape has "fieldBoxes": for each of "seller.pan", "billNumber", "date", "total" (and "subtotal", "vat"
    if present) give the box around the VALUE on the image as [ymin, xmin, ymax, xmax], integers scaled 0-1000
    relative to the image height and width. Omit a field you cannot locate.
""";

    /// <summary>The JSON shape for the default settings (read first + field boxes).</summary>
    public static readonly string User = BuildUser(ReadMode.TranscribeFirst, fieldBoxes: true);

    /// <summary>
    /// The extraction request. "transcription" comes first in the shape on purpose: models write JSON
    /// in order, so the bill is read out in full before any field is decided.
    /// </summary>
    public static string BuildUser(ReadMode mode, bool fieldBoxes)
    {
        var shape = ShapeBody;
        if (mode == ReadMode.TranscribeFirst)
            shape = shape.Replace("{\n  \"documentType\"", "{\n  \"transcription\": \"line 1\\nline 2\\n...\",\n  \"documentType\"");
        if (fieldBoxes)
            shape = shape.Replace("\n  \"isReceipt\": true,", "\n  \"fieldBoxes\": { \"seller.pan\": [0, 0, 0, 0], \"billNumber\": [0, 0, 0, 0], \"date\": [0, 0, 0, 0], \"total\": [0, 0, 0, 0] },\n  \"isReceipt\": true,");
        return "Extract this bill into JSON with exactly this shape:\n" + shape;
    }

    private const string ShapeBody = """
{
  "documentType": "hotel_bill",
  "seller": { "name": "string|null", "nameNative": "string|null", "address": "string|null", "pan": "string|null", "phones": ["string"] },
  "billNumber": "string|null",
  "dateRaw": "string|null", "dateCalendar": "AD|BS|null", "dateBs": "YYYY/MM/DD|null", "dateAd": "YYYY-MM-DD|null",
  "lineItems": [ { "description": "string", "quantityRaw": "string|null", "quantity": null, "unit": null, "rate": null, "amount": 0 } ],
  "subtotal": null, "discount": null, "serviceCharge": null, "vat": null, "advance": null, "total": 0,
  "warrantyMonths": null,
  "extraFields": { "Label as printed": "value as written" },
  "anomalies": [ { "field": "string", "note": "string" } ],
  "fieldConfidence": { "seller.name": 0.0, "seller.pan": 0.0, "billNumber": 0.0, "date": 0.0, "total": 0.0 },
  "isReceipt": true,
  "isLegible": true
}
""";

    /// <summary>
    /// User prompt for a second, template-guided read of a bill from a known shop:
    /// the shop's notes (date format, relabelled rows, which extra fields to expect).
    /// </summary>
    public static string WithTemplate(ReceiptTemplate t, string? learnedExamples = null, string? userPrompt = null)
    {
        var lines = new List<string>
        {
            userPrompt ?? User,
            "",
            $"This bill is from a known shop: {t.DisplayName}" + (t.Seller?.Pan is { } pan ? $" (PAN {pan})." : "."),
        };
        if (!string.IsNullOrWhiteSpace(t.ExtractionHints))
            lines.Add("Shop-specific notes:\n" + t.ExtractionHints.Trim());

        var extra = t.Fields.Keys.Where(k => k.StartsWith("extra:", StringComparison.Ordinal)).Select(k => k[6..]).ToList();
        if (extra.Count > 0)
            lines.Add("Fill extraFields for these printed labels if they have a value: " + string.Join(", ", extra) + ".");

        if (!string.IsNullOrWhiteSpace(learnedExamples))
            lines.Add(learnedExamples);

        lines.Add("Read the image carefully with these notes in mind. The examples are other bills: take the layout and the way values are written from them, never their values.");
        return string.Join("\n", lines);
    }
}
