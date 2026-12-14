using System.Text.Json;
using BillBox.Lottery;

namespace BillBox.Api;

public sealed record DrawPeriod(DateOnly Start, DateOnly End, DateOnly DrawDate, bool Approximate);

/// <summary>
/// Maps a purchase date to its draw period, using <see cref="DrawCycleFactory"/> from BillBox.Lottery so the API,
/// the rules and the tests share one definition of a cycle:
/// BS days 1–15 are drawn on the BS 16th, BS days 16–end on the 1st of the next BS month (bs-calendar.json).
/// Announced dates in App_Data/draw-calendar.json (or the shipped draw-calendar.json) override the draw date,
/// because IRD has moved draws (Shrawan 1–15, 2083 was announced on Shrawan 22).
/// ASSUMPTION: A27 — draw day = BS 16th for the 1st–15th, BS 1st of next month for the 16th–end (Kathmandu Post, B360, Jul 2026).
/// </summary>
public sealed class DrawCalendar
{
    private static readonly TimeZoneInfo Nepal = FindNepal();
    private readonly List<DrawCycleOverride> _official = new();

    /// <summary>Null only if bs-calendar.json is missing; then draw dates fall back to AD half-months.</summary>
    public BsCalendar? Calendar { get; }
    public DrawCycleFactory? Cycles { get; }

    public DrawCalendar(IWebHostEnvironment env, ILogger<DrawCalendar> log)
    {
        try { Calendar = BsCalendar.FromJson(File.ReadAllText(Path.Combine(env.ContentRootPath, "bs-calendar.json"))); }
        catch (Exception ex) when (ex is IOException or JsonException or FormatException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        { log.LogWarning(ex, "bs-calendar.json missing or unreadable; draw dates fall back to AD half-months"); }

        var path = Path.Combine(env.ContentRootPath, "App_Data", "draw-calendar.json");
        if (!File.Exists(path)) path = Path.Combine(env.ContentRootPath, "draw-calendar.json");   // shipped default
        if (File.Exists(path))
        {
            try
            {
                var rows = JsonSerializer.Deserialize<List<Row>>(File.ReadAllText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                _official.AddRange(rows.Select(r => new DrawCycleOverride(r.Start, r.End, r.DrawDate, r.AnnouncedOn)));
                log.LogInformation("Loaded {Count} official draw periods", _official.Count);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            { log.LogWarning(ex, "Could not read draw-calendar.json; using the rule"); }
        }
        if (Calendar is not null) Cycles = new DrawCycleFactory(Calendar, _official);
    }

    public static DateOnly TodayInNepal() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Nepal).DateTime);
    public static DateOnly ToNepalDate(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, Nepal).DateTime);

    public DrawPeriod For(DateOnly purchase)
    {
        // An announced period that doesn't line up with a BS half (kept for older draw-calendar.json files).
        var hit = _official.FirstOrDefault(p => purchase >= p.StartAd && purchase <= p.EndAd);
        if (Cycles?.For(purchase) is { } c)
            return new DrawPeriod(c.StartAd, c.EndAd, c.DrawDate, c.DrawDateSource == DateSource.Rule);
        if (hit is not null) return new DrawPeriod(hit.StartAd, hit.EndAd, hit.DrawDate, false);

        // Outside the BS table: AD half-months as a rough guess.
        var first = new DateOnly(purchase.Year, purchase.Month, 1);
        if (purchase.Day <= 15) return new DrawPeriod(first, first.AddDays(14), first.AddDays(15), true);
        var end = first.AddMonths(1).AddDays(-1);
        return new DrawPeriod(first.AddDays(15), end, end.AddDays(1), true);
    }

    private static TimeZoneInfo FindNepal()
    {
        foreach (var id in new[] { "Asia/Kathmandu", "Nepal Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;
        return TimeZoneInfo.CreateCustomTimeZone("NPT", new TimeSpan(5, 45, 0), "Nepal", "Nepal");
    }

    private sealed record Row(DateOnly Start, DateOnly End, DateOnly DrawDate, DateOnly? AnnouncedOn);
}
