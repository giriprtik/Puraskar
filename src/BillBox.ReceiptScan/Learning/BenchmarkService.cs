using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillBox.ReceiptScan.Learning;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BenchmarkStatus { Running, Done, Cancelled, Failed }

public sealed record BenchmarkRequest
{
    public List<string> Providers { get; init; } = new();
    /// <summary>Newest approved bills first; null = all.</summary>
    public int? Limit { get; init; }
    public List<string>? SampleIds { get; init; }
    public ReadMode ReadMode { get; init; } = ReadMode.TranscribeFirst;
    public bool FieldBoxes { get; init; } = true;
    public bool FocusedRereads { get; init; } = true;
    /// <summary>Use shop notes and other approved bills of the same shop (never the bill itself).</summary>
    public bool UseLearning { get; init; } = true;
    public string? Label { get; init; }
}

/// <summary>One bill read by one model, compared with what a person approved.</summary>
public sealed record BenchmarkBillResult(
    string Provider, string SampleId, string? Shop, bool Success, string? Error, long Ms,
    bool CriticalCorrect, ReceiptStatus? Status, List<string> FieldsChecked, List<FieldCorrection> Mismatches);

public sealed record BenchmarkProviderSummary(
    string Provider, int Bills, int Failures, double AvgSeconds,
    double CriticalAccuracy, int SilentErrors, int CaughtErrors,
    Dictionary<string, double> FieldAccuracy);

public sealed class BenchmarkRun
{
    public string Id { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public BenchmarkStatus Status { get; set; }
    public BenchmarkRequest Request { get; set; } = new();
    public int Total { get; set; }
    public int Done { get; set; }
    public string? Error { get; set; }
    public List<BenchmarkBillResult> Results { get; set; } = new();
    public List<BenchmarkProviderSummary> Summary { get; set; } = new();
}

public sealed record BenchmarkListItem(string Id, string? Label, DateTimeOffset CreatedAt, BenchmarkStatus Status,
    List<string> Providers, int Done, int Total, string Settings);

/// <summary>
/// Runs chosen models over approved bills and scores each against the approved values.
/// Models run in parallel (different APIs); bills run one at a time per model to respect rate limits.
/// "Silent errors" are bills where a key field was wrong but the scan said Verified — the number that
/// matters most for prize claims.
/// </summary>
public sealed class BenchmarkService(
    IServiceScopeFactory scopes,
    ILearningStore store,
    VisionProviderChain chain,
    IOptions<ReceiptScanOptions> options,
    ILogger<BenchmarkService> logger)
{
    private static readonly string[] Critical = { "seller.pan", "billNumber", "date", "total" };
    private readonly ConcurrentDictionary<string, (BenchmarkRun Run, CancellationTokenSource Cts)> _active = new();
    private readonly object _io = new();

    private static readonly JsonSerializerOptions Json = new(ReceiptJson.Options)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private string Folder
    {
        get
        {
            var path = options.Value.DataPath;
            if (!Path.IsPathRooted(path)) path = Path.Combine(Directory.GetCurrentDirectory(), path);
            path = Path.Combine(path, "benchmarks");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public BenchmarkRun Start(BenchmarkRequest request)
    {
        var providers = request.Providers.Distinct().ToList();
        var unknown = providers.Except(chain.ProviderNames).ToList();
        if (providers.Count == 0) throw new ArgumentException("Choose at least one model.");
        if (unknown.Count > 0) throw new ArgumentException($"Not configured with a key: {string.Join(", ", unknown)}.");

        var samples = store.All()
            .Where(s => s.Status == SampleStatus.Approved && s.Corrected is not null)
            .Where(s => request.SampleIds is null || request.SampleIds.Contains(s.Id))
            .OrderByDescending(s => s.ReviewedAt)
            .Take(request.Limit is > 0 ? request.Limit.Value : int.MaxValue)
            .ToList();
        if (samples.Count == 0) throw new ArgumentException("There are no approved bills to test on yet. Approve some on the Review page first.");

        var run = new BenchmarkRun
        {
            Id = FileLearningStore.NewId(), CreatedAt = DateTimeOffset.UtcNow, Status = BenchmarkStatus.Running,
            Request = request with { Providers = providers }, Total = samples.Count * providers.Count
        };
        var cts = new CancellationTokenSource();
        _active[run.Id] = (run, cts);
        _ = Task.Run(() => RunAsync(run, samples, cts.Token));
        return run;
    }

    public bool Cancel(string id)
    {
        if (!_active.TryGetValue(id, out var a)) return false;
        a.Cts.Cancel();
        return true;
    }

    public BenchmarkRun? Get(string id)
    {
        if (_active.TryGetValue(id, out var a)) return Snapshot(a.Run);
        if (!IsSafeId(id)) return null;
        var file = Path.Combine(Folder, id + ".json");
        return File.Exists(file) ? JsonSerializer.Deserialize<BenchmarkRun>(File.ReadAllText(file), Json) : null;
    }

    public IReadOnlyList<BenchmarkListItem> List()
    {
        var runs = new Dictionary<string, BenchmarkRun>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            try { var r = JsonSerializer.Deserialize<BenchmarkRun>(File.ReadAllText(file), Json); if (r is not null) runs[r.Id] = r; }
            catch (JsonException) { /* skip damaged */ }
        }
        foreach (var (id, a) in _active) runs[id] = Snapshot(a.Run);
        return runs.Values.OrderByDescending(r => r.CreatedAt).Select(r => new BenchmarkListItem(
            r.Id, r.Request.Label, r.CreatedAt, r.Status, r.Request.Providers, r.Done, r.Total, Describe(r.Request))).ToList();
    }

    public bool Delete(string id)
    {
        if (_active.ContainsKey(id) || !IsSafeId(id)) return false;
        var file = Path.Combine(Folder, id + ".json");
        if (!File.Exists(file)) return false;
        File.Delete(file);
        return true;
    }

    public static string Describe(BenchmarkRequest r) =>
        string.Join(" · ", new[]
        {
            r.ReadMode == ReadMode.TranscribeFirst ? "read first" : "fields only",
            r.FieldBoxes ? "field boxes" : null,
            r.FocusedRereads ? "focused re-reads" : null,
            r.UseLearning ? "shop learning" : "no learning"
        }.Where(x => x is not null));

    private async Task RunAsync(BenchmarkRun run, List<ReceiptSample> samples, CancellationToken ct)
    {
        try
        {
            var r = run.Request;
            var settingsFor = (string provider) => new ScanSettings
            {
                OnlyProvider = provider, ReadMode = r.ReadMode, FieldBoxes = r.FieldBoxes, FocusedRereads = r.FocusedRereads,
                SecondOpinion = false, GuidedRead = r.UseLearning ? GuidedReadMode.Auto : GuidedReadMode.Never,
                SkipDuplicateCheck = true
            };

            await Task.WhenAll(r.Providers.Select(provider => Task.Run(async () =>
            {
                foreach (var sample in samples)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = await ScoreOneAsync(provider, sample, settingsFor(provider), r.UseLearning, ct);
                    lock (run) { run.Results.Add(result); run.Done++; run.Summary = Summarise(run.Results, r.Providers); }
                }
            }, ct)));
            run.Status = BenchmarkStatus.Done;
        }
        catch (OperationCanceledException) { run.Status = BenchmarkStatus.Cancelled; }
        catch (Exception ex)
        {
            run.Status = BenchmarkStatus.Failed; run.Error = ex.Message;
            logger.LogError(ex, "Benchmark {Id} failed", run.Id);
        }
        finally
        {
            run.FinishedAt = DateTimeOffset.UtcNow;
            lock (run) run.Summary = Summarise(run.Results, run.Request.Providers);
            Save(run);
            _active.TryRemove(run.Id, out _);
        }
    }

    private async Task<BenchmarkBillResult> ScoreOneAsync(string provider, ReceiptSample sample, ScanSettings settings, bool useLearning, CancellationToken ct)
    {
        var shop = sample.Corrected!.Seller.Name ?? sample.Corrected.Seller.NameNative;
        var image = store.GetImage(sample.Id);
        if (image is null) return new(provider, sample.Id, shop, false, "photo missing", 0, false, null, new(), new());

        var sw = Stopwatch.StartNew();
        try
        {
            using var scope = scopes.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<ReceiptScanService>();
            var res = await scanner.ScanAsync(image, sample.MimeType, settings, ct);
            sw.Stop();

            var expected = sample.Corrected!;
            var mismatches = ReceiptDiff.Compare(res.Receipt, expected);
            var checkedGroups = ReceiptDiff.Groups.Where(g => LearningService.HasValue(res.Receipt, g) || LearningService.HasValue(expected, g)).ToList();
            var criticalOk = !mismatches.Any(m => Critical.Contains(ReceiptDiff.GroupOf(m.Field)));
            return new(provider, sample.Id, shop, true, null, sw.ElapsedMilliseconds, criticalOk, res.Status, checkedGroups, mismatches);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new(provider, sample.Id, shop, false, ex is AllProvidersFailedException a
                ? string.Join("; ", a.Attempts.Select(x => x.Error)) : ex.Message, sw.ElapsedMilliseconds, false, null, new(), new());
        }
    }

    public static List<BenchmarkProviderSummary> Summarise(IEnumerable<BenchmarkBillResult> results, IEnumerable<string> providers)
    {
        var all = results.ToList();
        return providers.Select(p =>
        {
            var mine = all.Where(r => r.Provider == p).ToList();
            var ok = mine.Where(r => r.Success).ToList();
            var fields = ReceiptDiff.Groups.ToDictionary(g => g, g =>
            {
                var relevant = ok.Where(r => r.FieldsChecked.Contains(g)).ToList();
                if (relevant.Count == 0) return -1.0;
                var right = relevant.Count(r => !r.Mismatches.Any(m => ReceiptDiff.GroupOf(m.Field) == g));
                return Math.Round(100.0 * right / relevant.Count, 1);
            }).Where(kv => kv.Value >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);

            return new BenchmarkProviderSummary(
                p, mine.Count, mine.Count(r => !r.Success),
                ok.Count == 0 ? 0 : Math.Round(ok.Average(r => r.Ms) / 1000.0, 1),
                ok.Count == 0 ? 0 : Math.Round(100.0 * ok.Count(r => r.CriticalCorrect) / ok.Count, 1),
                ok.Count(r => !r.CriticalCorrect && r.Status == ReceiptStatus.Verified),
                ok.Count(r => !r.CriticalCorrect && r.Status != ReceiptStatus.Verified),
                fields);
        }).ToList();
    }

    /// <summary>A copy that is safe to serialize while the run keeps adding results.</summary>
    private static BenchmarkRun Snapshot(BenchmarkRun run)
    {
        lock (run)
        {
            return new BenchmarkRun
            {
                Id = run.Id, CreatedAt = run.CreatedAt, FinishedAt = run.FinishedAt, Status = run.Status, Request = run.Request,
                Total = run.Total, Done = run.Done, Error = run.Error, Results = run.Results.ToList(), Summary = run.Summary.ToList()
            };
        }
    }

    private void Save(BenchmarkRun run)
    {
        var copy = Snapshot(run);
        lock (_io) File.WriteAllText(Path.Combine(Folder, run.Id + ".json"), JsonSerializer.Serialize(copy, Json));
    }

    private static bool IsSafeId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
