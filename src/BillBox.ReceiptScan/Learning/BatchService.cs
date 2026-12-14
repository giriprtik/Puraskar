using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using BillBox.ReceiptScan.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillBox.ReceiptScan.Learning;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatchItemStatus { Queued, Reading, Done, Failed }

public sealed class BatchItem
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public BatchItemStatus Status { get; set; }
    public string? SampleId { get; set; }
    public string? Error { get; set; }
    public ReceiptStatus? ScanStatus { get; set; }
    public string? Shop { get; set; }
    public string? BillNumber { get; set; }
    public decimal? Total { get; set; }

    [JsonIgnore] public byte[]? Image { get; set; }
    [JsonIgnore] public string MimeType { get; set; } = "image/jpeg";
}

public sealed class ReceiptBatch
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<BatchItem> Items { get; set; } = new();
    public int Done => Items.Count(i => i.Status is BatchItemStatus.Done or BatchItemStatus.Failed);
    public bool Finished => Items.All(i => i.Status is BatchItemStatus.Done or BatchItemStatus.Failed);
}

/// <summary>
/// Reads many bills (e.g. the pages of one PDF) in the background, one at a time, so free-tier rate
/// limits aren't hit and a slow model doesn't block the UI. Every bill becomes a Pending sample in the
/// review queue, exactly as if it had been scanned on its own. Batches live in memory; the samples they
/// create are stored as usual.
/// </summary>
public sealed class BatchService
{
    public const int MaxItems = 60;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<BatchService> _logger;
    private readonly Extraction.ReceiptScanOptions _opts;
    private readonly ConcurrentDictionary<string, ReceiptBatch> _batches = new();
    private readonly Channel<(ReceiptBatch Batch, BatchItem Item)> _queue = Channel.CreateUnbounded<(ReceiptBatch, BatchItem)>();

    public BatchService(IServiceScopeFactory scopes, IOptions<Extraction.ReceiptScanOptions> options, ILogger<BatchService> logger)
    {
        _scopes = scopes; _logger = logger; _opts = options.Value;
        _ = Task.Run(WorkAsync);
    }

    public ReceiptBatch Create(string name, IReadOnlyList<(string Name, byte[] Image, string MimeType)> files)
    {
        if (files.Count == 0) throw new ArgumentException("No pages or photos were sent.");
        if (files.Count > MaxItems) throw new ArgumentException($"A batch can hold up to {MaxItems} bills; this one has {files.Count}.");
        var allowed = _opts.EffectiveMimeTypes;
        foreach (var f in files)
        {
            if (f.Image.Length == 0) throw new ArgumentException($"{f.Name} is empty.");
            if (f.Image.Length > _opts.MaxImageBytes) throw new ArgumentException($"{f.Name} is larger than {_opts.MaxImageBytes / 1024} KB.");
            if (!allowed.Contains(f.MimeType)) throw new ArgumentException($"{f.Name}: unsupported type {f.MimeType}.");
        }

        var batch = new ReceiptBatch
        {
            Id = FileLearningStore.NewId(),
            Name = string.IsNullOrWhiteSpace(name) ? $"{files.Count} bills" : name.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
            Items = files.Select((f, i) => new BatchItem { Index = i + 1, Name = f.Name, Image = f.Image, MimeType = f.MimeType }).ToList()
        };
        _batches[batch.Id] = batch;
        foreach (var item in batch.Items) _queue.Writer.TryWrite((batch, item));
        Prune();
        return batch;
    }

    public ReceiptBatch? Get(string id) => _batches.TryGetValue(id, out var b) ? Snapshot(b) : null;

    /// <summary>Newest first; finished batches are kept until 20 newer ones exist.</summary>
    public IReadOnlyList<ReceiptBatch> List() => _batches.Values.OrderByDescending(b => b.CreatedAt).Select(Snapshot).ToList();

    /// <summary>A copy that is safe to serialize while the worker updates the batch.</summary>
    private static ReceiptBatch Snapshot(ReceiptBatch b)
    {
        lock (b)
        {
            return new ReceiptBatch
            {
                Id = b.Id, Name = b.Name, CreatedAt = b.CreatedAt,
                Items = b.Items.Select(i => new BatchItem
                {
                    Index = i.Index, Name = i.Name, Status = i.Status, SampleId = i.SampleId, Error = i.Error,
                    ScanStatus = i.ScanStatus, Shop = i.Shop, BillNumber = i.BillNumber, Total = i.Total
                }).ToList()
            };
        }
    }

    public int Retry(string id)
    {
        if (!_batches.TryGetValue(id, out var batch)) return -1;
        var failed = batch.Items.Where(i => i.Status == BatchItemStatus.Failed && i.Image is not null).ToList();
        foreach (var item in failed)
        {
            lock (batch) { item.Status = BatchItemStatus.Queued; item.Error = null; }
            _queue.Writer.TryWrite((batch, item));
        }
        return failed.Count;
    }

    public bool Dismiss(string id)
    {
        if (!_batches.TryGetValue(id, out var b)) return false;
        lock (b) { if (!b.Finished) return false; }
        return _batches.TryRemove(id, out _);
    }

    private async Task WorkAsync()
    {
        await foreach (var (batch, item) in _queue.Reader.ReadAllAsync())
        {
            lock (batch) item.Status = BatchItemStatus.Reading;
            try
            {
                using var scope = _scopes.CreateScope();
                var digitizer = scope.ServiceProvider.GetRequiredService<ReceiptDigitizer>();
                var result = await digitizer.DigitizeAsync(item.Image!, item.MimeType);
                var r = result.Scan.Receipt;
                lock (batch)
                {
                    item.Status = BatchItemStatus.Done;
                    item.SampleId = result.SampleId;
                    item.ScanStatus = result.Scan.Status;
                    item.Shop = r.Seller.Name ?? r.Seller.NameNative;
                    item.BillNumber = r.BillNumber;
                    item.Total = r.Total;
                    item.Image = null;                  // stored with the sample now
                }
            }
            catch (Exception ex)
            {
                lock (batch)
                {
                    item.Status = BatchItemStatus.Failed;
                    item.Error = ex is Extraction.AllProvidersFailedException a
                        ? "No model could read it: " + string.Join("; ", a.Attempts.Select(x => $"{x.Provider}: {x.Error}"))
                        : ex.Message;
                }
                _logger.LogWarning(ex, "Batch {Batch} item {Index} failed", batch.Id, item.Index);
            }
        }
    }

    private void Prune()
    {
        foreach (var old in _batches.Values.Where(b => { lock (b) return b.Finished; }).OrderByDescending(b => b.CreatedAt).Skip(20).ToList())
            _batches.TryRemove(old.Id, out _);
    }
}
