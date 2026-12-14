namespace BillBox.ReceiptScan.Extraction;

/// <summary>Reads the PRINTED template of a bill (not the handwritten values). Used once per new shop.</summary>
public static class LayoutPrompt
{
    public const string System = """
You transcribe the PRE-PRINTED layout of bills and receipts from Nepal.
Ignore everything handwritten or stamped (but if a printed label is crossed out and replaced by hand, use the handwritten label) — item names, amounts, dates, signatures; only describe what the printing press put on the paper.
Copy Devanagari text exactly as printed, including punctuation such as "।" and "॥". Do not translate.
Return ONLY one JSON object, no prose.
""";

    public const string User = """
Describe the printed template of this bill with exactly this JSON shape:
{
  "invocation": "blessing line above the name, e.g. ॥ श्री गणेशाय नमः ॥, or null",
  "title": "shop name as printed in the header",
  "subtitle": "address line under the name, or null",
  "headerLines": ["any other printed header lines"],
  "labels": {
    "billNumber": "label printed before the bill number, e.g. बि.नं.",
    "pan": "label before the PAN boxes, e.g. प्यान नं.",
    "dateBs": "label before the date, e.g. मिति",
    "warranty": "label before the warranty period, or omit",
    "warrantyUnit": "unit printed after the warranty period, e.g. महिना, or omit",
    "itemName": "item column header",
    "quantity": "quantity column header",
    "rate": "rate column header",
    "amount": "amount column header",
    "rupees": "rupees sub-header, e.g. रु., or omit",
    "paisa": "paisa sub-header, e.g. पै., or omit",
    "subtotal": "label of the items subtotal row if a separate grand total follows, e.g. Total or Sub Total, or omit",
    "discount": "label of the discount row, or omit",
    "serviceCharge": "label of the service charge row, e.g. 10% Service Charge, or omit",
    "vat": "label of the VAT row, or omit",
    "advance": "label of the advance row, or omit",
    "total": "label of the final total row, e.g. जम्मा or G. Total"
  },
  "extraLabels": ["other printed field labels in the header that take a handwritten value, e.g. Name, Nationality, Room No"],
  "hasPaisaColumn": true,
  "termsTitle": "heading of the terms box, or null",
  "terms": ["each printed rule, WITHOUT its leading number"],
  "footerTitle": "large footer caption, or null",
  "footerLines": ["other footer lines such as Facebook page or notes"],
  "phones": ["printed phone numbers, ASCII digits"],
  "theme": { "primary": "#hex of the main print ink colour", "paper": "#hex of the paper colour" }
}
""";
}
