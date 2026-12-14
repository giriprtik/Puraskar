using System.Text.Json;

namespace BillBox.Lottery;

/// <summary>A Bikram Sambat date as printed on a bill.</summary>
public readonly record struct BsDate(int Year, int Month, int Day) : IComparable<BsDate>
{
    public const int MinYear = 2050, MaxYear = 2099;

    public int CompareTo(BsDate o) => (Year, Month, Day).CompareTo((o.Year, o.Month, o.Day));
    public override string ToString() => $"{Year:D4}/{Month:D2}/{Day:D2}";

    /// <summary>"2083/08/20", "२०८३-०८-२०", "2083.8.20". Null when it isn't a plausible BS date (e.g. an AD year).</summary>
    public static BsDate? TryParse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var parts = EdgeCases.AsciiDigits(s).Trim().Split(new[] { '/', '-', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !int.TryParse(parts[0], out var y) || !int.TryParse(parts[1], out var m) || !int.TryParse(parts[2], out var d)) return null;
        if (y < MinYear || y > MaxYear || m is < 1 or > 12 || d is < 1 or > 32) return null;
        return new BsDate(y, m, d);
    }
}

public interface IBsCalendar
{
    int DaysIn(int year, int month);
    BsDate? ToBs(DateOnly ad);
    DateOnly? ToAd(BsDate bs);
    bool Covers(DateOnly ad);
}

/// <summary>
/// Bikram Sambat calendar from a month-length table (bs-calendar.json, generated from the app's calendar library by
/// client/scripts/build-bs-calendar.mjs), so server and app agree day for day.
/// </summary>
public sealed class BsCalendar : IBsCalendar
{
    private readonly DateOnly _firstAd;
    private readonly int _firstYear;
    private readonly int[][] _months;

    public BsCalendar(DateOnly firstAd, int firstYear, int[][] months)
    {
        if (months.Length == 0 || months.Any(m => m.Length != 12 || m.Any(d => d is < 29 or > 32)))
            throw new ArgumentException("Each BS year needs 12 month lengths between 29 and 32.", nameof(months));
        _firstAd = firstAd; _firstYear = firstYear; _months = months;
    }

    public static BsCalendar FromJson(string json)
    {
        var root = JsonDocument.Parse(json).RootElement;
        var years = root.GetProperty("years").EnumerateObject()
            .Select(p => (Year: int.Parse(p.Name), Days: p.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray()))
            .OrderBy(x => x.Year).ToList();
        for (var i = 1; i < years.Count; i++)
            if (years[i].Year != years[i - 1].Year + 1) throw new FormatException("BS years must be consecutive.");
        return new BsCalendar(DateOnly.Parse(root.GetProperty("firstDayAd").GetString()!), years[0].Year, years.Select(x => x.Days).ToArray());
    }

    public int FirstYear => _firstYear;
    public int LastYear => _firstYear + _months.Length - 1;

    public int DaysIn(int year, int month)
    {
        if (year < _firstYear || year > LastYear || month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(year), $"{year}/{month} is outside the BS table.");
        return _months[year - _firstYear][month - 1];
    }

    public bool Covers(DateOnly ad) => ToBs(ad) is not null;

    public BsDate? ToBs(DateOnly ad)
    {
        var offset = ad.DayNumber - _firstAd.DayNumber;
        if (offset < 0) return null;
        for (var y = 0; y < _months.Length; y++)
            for (var m = 0; m < 12; m++)
            {
                if (offset < _months[y][m]) return new BsDate(_firstYear + y, m + 1, offset + 1);
                offset -= _months[y][m];
            }
        return null;
    }

    public DateOnly? ToAd(BsDate bs)
    {
        if (bs.Year < _firstYear || bs.Year > LastYear || bs.Month is < 1 or > 12) return null;
        if (bs.Day < 1 || bs.Day > DaysIn(bs.Year, bs.Month)) return null;   // e.g. Poush 30 in a 29-day Poush
        var days = 0;
        for (var y = _firstYear; y < bs.Year; y++) days += _months[y - _firstYear].Sum();
        for (var m = 1; m < bs.Month; m++) days += DaysIn(bs.Year, m);
        return _firstAd.AddDays(days + bs.Day - 1);
    }
}

/// <summary>An announced draw that differs from the rule (IRD moved it). Wins over the rule for its dates.</summary>
public sealed record DrawCycleOverride(DateOnly StartAd, DateOnly EndAd, DateOnly DrawDate, DateOnly? AnnouncedOn = null);

/// <summary>
/// Draw cycles: BS days 1–15 drawn on the 16th, BS days 16–end drawn on the 1st of the next month.
/// Official overrides replace the draw date (and announcement) of the cycle they cover.
/// </summary>
public sealed class DrawCycleFactory(IBsCalendar calendar, IReadOnlyList<DrawCycleOverride>? official = null)
{
    private readonly IReadOnlyList<DrawCycleOverride> _official = official ?? [];

    public DrawCycle? For(DateOnly ad, DateTimeOffset? now = null)
    {
        if (calendar.ToBs(ad) is not { } bs) return null;
        return Build(bs.Year, bs.Month, bs.Day >= LotteryConstants.FirstDayOfSecondHalf ? 2 : 1, now);
    }

    public DrawCycle? ById(string id, DateTimeOffset? now = null)
    {
        var p = id.Split('-');
        return p.Length == 3 && int.TryParse(p[0], out var y) && int.TryParse(p[1], out var m) && p[2] is "H1" or "H2"
            ? Build(y, m, p[2] == "H1" ? 1 : 2, now) : null;
    }

    /// <summary>The cycle that contains today (Nepal time), then the next ones.</summary>
    public IEnumerable<DrawCycle> From(DateTimeOffset now, int count)
    {
        var c = For(EdgeCases.NepalDate(now), now);
        for (var i = 0; c is not null && i < count; i++)
        {
            yield return c;
            c = For(c.EndAd.AddDays(1), now);
        }
    }

    private DrawCycle? Build(int year, int month, int half, DateTimeOffset? now)
    {
        int days;
        try { days = calendar.DaysIn(year, month); } catch (ArgumentOutOfRangeException) { return null; }
        var startBs = new BsDate(year, month, half == 1 ? 1 : LotteryConstants.FirstDayOfSecondHalf);
        var endBs = new BsDate(year, month, half == 1 ? LotteryConstants.FirstDayOfSecondHalf - 1 : days);
        var startAd = calendar.ToAd(startBs)!.Value;
        var endAd = calendar.ToAd(endBs)!.Value;
        var c = new DrawCycle
        {
            Id = $"{year:D4}-{month:D2}-H{half}",
            BsYear = year, BsMonth = month, Half = half,
            StartBs = startBs, EndBs = endBs, StartAd = startAd, EndAd = endAd,
            RegistrationClosesAt = EdgeCases.EndOfNepalDay(endAd),
            DrawDate = endAd.AddDays(1),                       // BS 16th, or BS 1st of next month
            DrawDateSource = DateSource.Rule,
        };
        c.DailyPrizeCount = c.Days;   // ASSUMPTION: A31 — one daily prize per day of the cycle (17 in a 32-day month's second half)
        var o = _official.FirstOrDefault(x => x.StartAd <= endAd && x.EndAd >= startAd);
        if (o is not null) { c.DrawDate = o.DrawDate; c.AnnouncedOn = o.AnnouncedOn; c.DrawDateSource = DateSource.Official; }
        if (now is { } t)
        {
            var today = EdgeCases.NepalDate(t);
            c.Status = today < c.StartAd ? DrawCycleStatus.Upcoming
                : t <= c.RegistrationClosesAt ? DrawCycleStatus.Open
                : c.AnnouncedOn is { } a && today > a.AddDays(LotteryConstants.ClaimWindowDays) ? DrawCycleStatus.Settled
                : c.AnnouncedOn is not null ? DrawCycleStatus.Announced
                : today >= c.DrawDate ? DrawCycleStatus.Drawn : DrawCycleStatus.Closed;
        }
        return c;
    }
}
