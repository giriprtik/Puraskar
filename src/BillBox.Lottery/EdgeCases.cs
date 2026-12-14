using System.Globalization;
using System.Text.RegularExpressions;

namespace BillBox.Lottery;

/// <summary>
/// Input clean-up the rules rely on. Every handler is total (never throws) and returns null when the input
/// can't be made valid, so a rule can report it instead of crashing. EC-xx ids match docs/VALIDATION_MATRIX.md.
/// </summary>
public static partial class EdgeCases
{
    // EC-01: Devanagari digits (०-९) anywhere: amounts, PANs, dates, phone numbers.
    public static string AsciiDigits(string s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        var a = s.ToCharArray();
        for (var i = 0; i < a.Length; i++) if (a[i] is >= '०' and <= '९') a[i] = (char)('0' + (a[i] - '०'));
        return new string(a);
    }

    // EC-02: PAN printed with spaces, dashes, boxes or Devanagari digits → 9 digits; anything else → null.
    public static string? NormalizePan(string? pan)
    {
        if (string.IsNullOrWhiteSpace(pan)) return null;
        var d = new string(AsciiDigits(pan).Where(char.IsAsciiDigit).ToArray());
        return d.Length == LotteryConstants.PanLength ? d : null;
    }

    // EC-03: Obviously fake PANs (000000000, 111111111, 123456789) are not "PAN-registered".
    public static bool IsPlaceholderPan(string pan) =>
        pan.Distinct().Count() == 1 || pan is "123456789" or "987654321";

    // EC-04: Amounts as printed: "1,33,334.00", "रु. १,२००", "Rs 1200/-", "NPR 99.999".
    //        Rounded to paisa half-away-from-zero; negative or unparsable → null.
    public static decimal? ParseAmount(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Currency().Replace(AsciiDigits(raw), "").Replace("/-", "");
        s = NonAmount().Replace(s, "");
        if (s.Count(c => c == '.') > 1 || s.Length == 0) return null;
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v >= 0
            ? Math.Round(v, 2, MidpointRounding.AwayFromZero) : null;
    }
    [GeneratedRegex(@"[^0-9.]")] private static partial Regex NonAmount();
    [GeneratedRegex(@"(?i)(npr|nrs|rs|रु|रू)\s*\.?")] private static partial Regex Currency();

    // EC-05: Nepali mobile numbers: +977 / 00977 / 977 prefixes, spaces, dashes. Must be 10 digits starting 96/97/98.
    public static string? NormalizeMobile(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var d = new string(AsciiDigits(phone).Where(char.IsAsciiDigit).ToArray());
        if (d.StartsWith("00977")) d = d[5..];
        else if (d.Length == 13 && d.StartsWith("977")) d = d[3..];
        return MobileRe().IsMatch(d) ? d : null;
    }
    // ASSUMPTION: A29 — NTC (984/985/986, 974/975/976), Ncell (980/981/982), Smart (961/962/988) all start 96/97/98.
    [GeneratedRegex(@"^9[678]\d{8}$")] private static partial Regex MobileRe();

    // EC-06: Bill numbers: trimmed, upper-case, inner whitespace removed ("inv - 0012" = "INV-0012"). Leading zeros kept:
    //        "0012" and "12" can be different bills.
    public static string NormalizeBillNumber(string? billNo) =>
        string.IsNullOrWhiteSpace(billNo) ? "" : Whitespace().Replace(AsciiDigits(billNo).Trim().ToUpperInvariant(), "");
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();

    // EC-07: Bill numbers restart every fiscal year, so a duplicate is the same seller + number in the same BS fiscal year.
    public static string DuplicateKey(string sellerPan, string billNumber, BsDate? billDateBs) =>
        $"{sellerPan}|{NormalizeBillNumber(billNumber)}|{(billDateBs is { } b ? FiscalYear(b) : "?")}";

    /// <summary>BS fiscal year label: Shrawan (month 4) 2083 – Asar 2084 → "2083/84".</summary>
    public static string FiscalYear(BsDate d)
    {
        var start = d.Month >= 4 ? d.Year : d.Year - 1;
        return $"{start}/{(start + 1) % 100:D2}";
    }

    // EC-08: A date printed in the BS field with an AD year (2026/08/12) or vice versa: classify by the year alone.
    public static (DateOnly? Ad, BsDate? Bs) SortDates(string? adField, string? bsField)
    {
        DateOnly? ad = null; BsDate? bs = null;
        foreach (var raw in new[] { adField, bsField })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var asBs = BsDate.TryParse(raw);
            if (asBs is not null) { bs ??= asBs; continue; }
            var p = AsciiDigits(raw).Split(new[] { '/', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 3 && int.TryParse(p[0], out var y) && int.TryParse(p[1], out var m) && int.TryParse(p[2], out var d)
                && y is >= 1990 and < BsDate.MinYear && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
                ad ??= new DateOnly(y, m, d);
        }
        return (ad, bs);
    }

    // EC-09: "Today", deadlines and windows are Nepal time (UTC+05:45, no DST), never server time.
    public static DateOnly NepalDate(DateTimeOffset t) => DateOnly.FromDateTime(t.ToOffset(LotteryConstants.NepalOffset).DateTime);
    public static DateTimeOffset EndOfNepalDay(DateOnly d) =>
        new DateTimeOffset(d.ToDateTime(new TimeOnly(23, 59, 59, 999)), LotteryConstants.NepalOffset);

    // EC-10: Excluded seller categories from the shop name and item text (English, romanised and Devanagari).
    public static SellerCategory DetectCategory(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return SellerCategory.General;
        foreach (var (cat, re) in CategoryRules) if (re.IsMatch(text)) return cat;
        return SellerCategory.General;
    }
    // ASSUMPTION: A30 — keyword lists are a first pass; the user can override the category on the review screen.
    private static readonly (SellerCategory, Regex)[] CategoryRules =
    [
        (SellerCategory.Government, new(@"(government\s+of\s+nepal|नेपाल\s*सरकार|municipality|नगरपालिका|गाउँपालिका|ministry|मन्त्रालय|department\s+of|विभाग|nepal\s+oil\s+corporation|सरकारी)", RegexOptions.IgnoreCase)),
        (SellerCategory.Telecom, new(@"(nepal\s*telecom|\bntc\b|ncell|smart\s*telecom|telecom|recharge\s*card|टेलिकम)", RegexOptions.IgnoreCase)),
        (SellerCategory.Internet, new(@"(internet|broadband|worldlink|vianet|subisu|classic\s*tech|dishhome\s*fibernet|\bisp\b|इन्टरनेट)", RegexOptions.IgnoreCase)),
        (SellerCategory.Electricity, new(@"(electricity|vidhyut|बिजुली|विद्युत|power\s+bill|\bnea\b|nepal\s+electricity)", RegexOptions.IgnoreCase)),
        (SellerCategory.Airline, new(@"(airlines?\b|air\s*ticket|boarding\s*pass|buddha\s*air|yeti\s*airlines|shree\s*airlines|हवाई)", RegexOptions.IgnoreCase)),
        (SellerCategory.Vehicle, new(@"(automobiles?|motors?\b|motorcycles?|scooter|two\s*wheeler|vehicle|गाडी|सवारी|मोटरसाइकल|e-?rickshaw|tractor)", RegexOptions.IgnoreCase)),
    ];

    // EC-11: Business buyer: a buyer PAN on the bill alone isn't proof (individuals have PANs too); M/s, Pvt. Ltd,
    //        "traders" etc. in the buyer name are.
    public static bool? BuyerLooksBusiness(string? buyerName, string? buyerPan)
    {
        if (!string.IsNullOrWhiteSpace(buyerName) && BusinessName().IsMatch(buyerName)) return true;
        return string.IsNullOrWhiteSpace(buyerPan) ? false : null;   // PAN with no business name: unknown
    }
    [GeneratedRegex(@"(\bm/s\b|pvt\.?\s*ltd|private\s+limited|\bltd\b|traders|enterprises?|suppliers?|industries|company|co\.\s|प्रा\.?\s*लि|लिमिटेड|ट्रेडर्स|उद्योग)", RegexOptions.IgnoreCase)]
    private static partial Regex BusinessName();

    // EC-12: Coupon codes as shown/pasted: "1234 5678 9012", "१२३४-५६७८-९०१२" → 12 digits; else null.
    public static string? NormalizeCoupon(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var d = new string(AsciiDigits(code).Where(char.IsAsciiDigit).ToArray());
        return d.Length == LotteryConstants.CouponLength ? d : null;
    }

    // EC-13: Image type by magic number, not by the file name or the declared content type.
    public static string? SniffImageType(ReadOnlySpan<byte> h) =>
        h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF ? "image/jpeg"
        : h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47 ? "image/png"
        : h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F' && h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P' ? "image/webp"
        : null;

    // EC-14: Bank account numbers: digits only, 8–20 long; only the last four are kept.
    public static string? NormalizeAccount(string? acc)
    {
        if (string.IsNullOrWhiteSpace(acc)) return null;
        var d = new string(AsciiDigits(acc).Where(char.IsAsciiDigit).ToArray());
        return d.Length is >= 8 and <= 20 && d.Length == AsciiDigits(acc).Count(c => !char.IsWhiteSpace(c) && c != '-') ? d : null;
    }
    public static string? Last4(string? acc) => acc is { Length: >= 4 } ? acc[^4..] : null;

    /// <summary>Instrument → channel. Only cash is manual.</summary>
    public static EntryChannel ChannelOf(PaymentInstrument i) => i == PaymentInstrument.Cash ? EntryChannel.Cash : EntryChannel.Digital;

    /// <summary>App/receipt payment labels → instrument ("esewa", "khalti" and "fonepay" are wallets).</summary>
    public static PaymentInstrument InstrumentOf(string? method) => (method ?? "").Trim().ToLowerInvariant() switch
    {
        "cash" or "नगद" => PaymentInstrument.Cash,
        "qr" or "fonepay" or "nepalpay" => PaymentInstrument.Qr,
        "card" or "debit" or "credit" => PaymentInstrument.Card,
        "wallet" or "esewa" or "khalti" or "imepay" => PaymentInstrument.Wallet,
        "mobilebanking" or "mobile-banking" or "connectips" => PaymentInstrument.MobileBanking,
        _ => PaymentInstrument.Other,
    };

    /// <summary>Document type labels from the receipt reader → invoice kind.</summary>
    public static InvoiceKind InvoiceKindOf(string? docType, bool vatShown) => (docType ?? "").ToLowerInvariant() switch
    {
        "tax_invoice" => vatShown ? InvoiceKind.VatInvoice : InvoiceKind.PanInvoice,
        "abbreviated_tax_invoice" => InvoiceKind.AbbreviatedTaxInvoice,
        "cash_memo" => InvoiceKind.CashMemo,
        "estimate" => InvoiceKind.Estimate,
        "hotel_bill" or "restaurant_bill" or "guarantee_card" => vatShown ? InvoiceKind.VatInvoice : InvoiceKind.PanInvoice,
        _ => vatShown ? InvoiceKind.VatInvoice : InvoiceKind.Unknown,
    };
}
