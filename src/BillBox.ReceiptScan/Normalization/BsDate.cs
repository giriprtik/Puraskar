namespace BillBox.ReceiptScan.Normalization;

/// <summary>
/// Bikram Sambat date as written on Nepali bills.
/// <para>
/// <see cref="ApproximateAd"/> is deliberately approximate (±3 days): it uses average month
/// lengths, which is enough for "is this date in the future / too old" checks.
/// If you need exact BS→AD (e.g. for the IRD claim window), swap in a real
/// year-by-year month-length table and keep this type's API.
/// </para>
/// </summary>
public readonly record struct BsDate(int Year, int Month, int Day)
{
    public const int ApproximationToleranceDays = 3;

    // Typical month lengths (Baisakh..Chaitra). Real lengths vary 29–32 by year.
    private static readonly int[] TypicalMonthDays = { 31, 31, 32, 31, 31, 31, 30, 29, 30, 29, 30, 30 };

    public static bool TryParse(string? input, out BsDate date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var parts = NepaliText.ToAsciiDigits(input)
            .Split(new[] { '/', '-', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !parts.All(p => p.All(char.IsAsciiDigit))) return false;

        var n = parts.Select(int.Parse).ToArray();
        // Accept YYYY/MM/DD and DD/MM/YYYY.
        var (y, m, d) = parts[0].Length == 4 ? (n[0], n[1], n[2])
                      : parts[2].Length == 4 ? (n[2], n[1], n[0])
                      : (-1, -1, -1);

        if (y is < 1970 or > 2150 || m is < 1 or > 12 || d is < 1 or > 32) return false;
        date = new BsDate(y, m, d);
        return true;
    }

    /// <summary>BS new year falls on ~14 April of AD (Year - 57).</summary>
    public DateOnly ApproximateAd()
    {
        var start = new DateOnly(Year - 57, 4, 14);
        var offset = TypicalMonthDays.Take(Month - 1).Sum() + (Day - 1);
        return start.AddDays(offset);
    }

    public override string ToString() => $"{Year:D4}/{Month:D2}/{Day:D2}";
}
