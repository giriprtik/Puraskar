namespace BillBox.ReceiptScan.Models;

/// <summary>
/// The pre-printed part of a bill (header, labels, terms, footer, colours), as opposed to
/// the handwritten values in <see cref="ExtractedReceipt"/>. Stored on a template so a clean
/// digital copy can be rendered for every receipt from that shop.
/// </summary>
public sealed class ReceiptLayout
{
    /// <summary>Blessing line above the shop name, e.g. "॥ श्री गणेशाय नमः ॥".</summary>
    public string? Invocation { get; set; }

    /// <summary>Shop name exactly as printed in the header.</summary>
    public string? Title { get; set; }

    /// <summary>Address line(s) under the name.</summary>
    public string? Subtitle { get; set; }

    /// <summary>Other printed header lines (registration no., tagline...).</summary>
    public List<string> HeaderLines { get; set; } = new();

    /// <summary>
    /// Printed labels keyed by field: billNumber, pan, dateBs, warranty, warrantyUnit,
    /// itemName, quantity, rate, amount, rupees, paisa, subtotal, discount, serviceCharge, vat, advance, total.
    /// </summary>
    public Dictionary<string, string> Labels { get; set; } = new();

    /// <summary>Printed header labels that take a handwritten value (Name, Nationality, Room No...).</summary>
    public List<string> ExtraLabels { get; set; } = new();

    /// <summary>The amount column is split into रु. / पै.</summary>
    public bool HasPaisaColumn { get; set; }

    public string? TermsTitle { get; set; }

    /// <summary>Printed terms, one per line, without their numbers.</summary>
    public List<string> Terms { get; set; } = new();

    /// <summary>Big footer caption, e.g. "ग्यारेन्टी कार्ड".</summary>
    public string? FooterTitle { get; set; }

    /// <summary>Other footer lines: social pages, notes, opening hours.</summary>
    public List<string> FooterLines { get; set; } = new();

    public List<string> Phones { get; set; } = new();

    public LayoutTheme Theme { get; set; } = new();
}

public sealed class LayoutTheme
{
    /// <summary>Main ink colour of the print (borders, headings).</summary>
    public string Primary { get; set; } = "#8B1E52";

    /// <summary>Paper colour of the bill.</summary>
    public string Paper { get; set; } = "#FBE4EE";
}
