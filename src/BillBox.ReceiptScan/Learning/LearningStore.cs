using System.Collections.Concurrent;
using System.Text.Json;
using BillBox.ReceiptScan.Extraction;

namespace BillBox.ReceiptScan.Learning;

/// <summary>
/// Where scanned bills are kept for review and learning. The file store below is for the
/// standalone service; in BillBox, implement this over your database and blob storage.
/// </summary>
public interface ILearningStore
{
    ReceiptSample? Get(string id);
    IReadOnlyList<ReceiptSample> All();
    byte[]? GetImage(string id);

    /// <summary>A pending sample for the same photo, so re-reading a photo updates it instead of adding another.</summary>
    ReceiptSample? FindPendingByImage(string imageSha256);

    void Save(ReceiptSample sample, byte[]? image = null);
    bool Delete(string id);
}

/// <summary>
/// One folder per sample: {DataPath}/samples/{id}/sample.json + image.jpg.
/// Everything is loaded into memory at start-up; fine for tens of thousands of bills.
/// </summary>
public sealed class FileLearningStore : ILearningStore
{
    private readonly string _root;
    private readonly ConcurrentDictionary<string, ReceiptSample> _samples = new();
    private readonly object _write = new();

    private static readonly JsonSerializerOptions Json = new(ReceiptJson.Options)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public FileLearningStore(string dataPath)
    {
        _root = Path.Combine(dataPath, "samples");
        Directory.CreateDirectory(_root);
        foreach (var dir in Directory.EnumerateDirectories(_root))
        {
            var file = Path.Combine(dir, "sample.json");
            if (!File.Exists(file)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<ReceiptSample>(File.ReadAllText(file), Json);
                if (s is not null) _samples[s.Id] = s;
            }
            catch (JsonException) { /* skip a damaged file rather than failing start-up */ }
        }
    }

    public string Root => _root;

    public ReceiptSample? Get(string id) => IsSafeId(id) && _samples.TryGetValue(id, out var s) ? s : null;

    public IReadOnlyList<ReceiptSample> All() => _samples.Values.OrderByDescending(s => s.CreatedAt).ToList();

    public byte[]? GetImage(string id)
    {
        if (!IsSafeId(id)) return null;
        var path = Path.Combine(_root, id, "image.jpg");
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public ReceiptSample? FindPendingByImage(string imageSha256) =>
        _samples.Values.FirstOrDefault(s => s.Status == SampleStatus.Pending && s.ImageSha256 == imageSha256);

    public void Save(ReceiptSample sample, byte[]? image = null)
    {
        if (!IsSafeId(sample.Id)) throw new ArgumentException("Invalid sample id.");
        lock (_write)
        {
            var dir = Path.Combine(_root, sample.Id);
            Directory.CreateDirectory(dir);
            if (image is not null) File.WriteAllBytes(Path.Combine(dir, "image.jpg"), image);
            var tmp = Path.Combine(dir, "sample.json.tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(sample, Json));
            File.Move(tmp, Path.Combine(dir, "sample.json"), overwrite: true);
            _samples[sample.Id] = sample;
        }
    }

    public bool Delete(string id)
    {
        if (!IsSafeId(id)) return false;
        lock (_write)
        {
            var dir = Path.Combine(_root, id);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return _samples.TryRemove(id, out _);
        }
    }

    public static string NewId() => $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    /// <summary>Ids come from URLs: allow only our own format, never path separators.</summary>
    private static bool IsSafeId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
