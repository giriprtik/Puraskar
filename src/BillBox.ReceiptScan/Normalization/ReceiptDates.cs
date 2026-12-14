using System.Globalization;

namespace BillBox.ReceiptScan.Normalization;

/// <summary>
/// Decides whether a bill date is Bikram Sambat or Gregorian and puts it in the right field.
/// <para>
/// The year settles it: BS years on current bills are 2050+ (BS 2050 ≈ AD 1993) and AD years are
/// below 2050, so there is no overlap for any bill printed in the last 30 years or the next 20.
/// 2-digit years ("17-04-13", "18/8/83") become 20yy, so ≥50 reads as BS and &lt;50 as AD.
/// Day-month order follows Nepali practice: DD-MM-YYYY when the year is last.
/// </para>
/// </summary>
public static class ReceiptDates
{
    public const int BsYearFloor = 2050;

    public static void Normalize(Models.ExtractedReceipt r)
    {
        var hint = r.DateCalendar?.Trim().ToUpperInvariant();
        DateParts? parts = Parse(r.DateBs, hint) ?? Parse(r.DateAd, hint) ?? Parse(r.DateRaw, hint);

        r.DateBs = null;
        r.DateAd = null;
        if (parts is not { } p) { r.DateCalendar = null; return; }

        if (p.Year >= BsYearFloor)
        {
            r.DateCalendar = "BS";
            r.DateBs = new BsDate(p.Year, p.Month, p.Day).ToString();
        }
        else
        {
            r.DateCalendar = "AD";
            r.DateAd = new DateOnly(p.Year, p.Month, p.Day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The date to use for checks: exact for AD bills, approximate (±3 days) for BS bills.</summary>
    public static DateOnly? EffectiveAdDate(Models.ExtractedReceipt r, out bool approximate)
    {
        approximate = false;
        if (BsDate.TryParse(r.DateBs, out var bs)) { approximate = true; return bs.ApproximateAd(); }
        if (DateOnly.TryParseExact(r.DateAd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ad)) return ad;
        return null;
    }

    private readonly record struct DateParts(int Year, int Month, int Day);

    private static DateParts? Parse(string? input, string? calendarHint)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var parts = NepaliText.ToAsciiDigits(input)
            .Split(new[] { '/', '-', '.', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.All(char.IsAsciiDigit)).ToArray();
        if (parts.Length != 3) return null;

        int y, m, d;
        if (parts[0].Length == 4) (y, m, d) = (int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
        else if (parts[2].Length is 4 or 2) (y, m, d) = (ExpandYear(parts[2], calendarHint), int.Parse(parts[1]), int.Parse(parts[0]));
        else return null;

        // Month/day swapped (e.g. 04-17-13 written US-style): only fix when unambiguous.
        if (m > 12 && d <= 12) (m, d) = (d, m);

        if (y is < 1990 or > 2150 || m is < 1 or > 12 || d is < 1 or > 32) return null;
        if (y < BsYearFloor && d > DateTime.DaysInMonth(y, m)) return null; // real AD calendar check
        return new DateParts(y, m, d);
    }

    /// <summary>
    /// "13" → 2013 (AD), "83" → 2083 (BS): both calendars are in the 2000s, so the expanded
    /// year then decides AD vs BS. If the model says BS but the year is small (e.g. "13"),
    /// trust the year: a BS 2013 bill would be from 1956 AD.
    /// </summary>
    private static int ExpandYear(string yy, string? calendarHint) => yy.Length == 4 ? int.Parse(yy) : 2000 + int.Parse(yy);
}
