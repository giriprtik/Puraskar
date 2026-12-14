using System.Text.Json;
using System.Text.Json.Serialization;

namespace BillBox.Api;

/// <summary>
/// File-backed store for local runs (App_Data/billbox.json). Every read and write goes through one gate,
/// so callers must project what they need inside the delegate. Swap for EF Core + PostgreSQL in production.
/// </summary>
public sealed class JsonStore
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private StoreData _data;

    public string ReceiptDir { get; }

    public JsonStore(IWebHostEnvironment env)
    {
        var dir = Path.Combine(env.ContentRootPath, "App_Data");
        ReceiptDir = Path.Combine(dir, "receipts");
        Directory.CreateDirectory(ReceiptDir);
        _path = Path.Combine(dir, "billbox.json");
        _data = Load();
    }

    private StoreData Load() => File.Exists(_path)
        ? JsonSerializer.Deserialize<StoreData>(File.ReadAllText(_path), Opts) ?? new StoreData()
        : new StoreData();

    public async Task<T> ReadAsync<T>(Func<StoreData, T> read)
    {
        await _gate.WaitAsync();
        try { return read(_data); }
        finally { _gate.Release(); }
    }

    public async Task<T> WriteAsync<T>(Func<StoreData, T> write)
    {
        await _gate.WaitAsync();
        try
        {
            T result;
            try { result = write(_data); }
            catch { _data = Load(); throw; }   // discard half-applied changes
            var tmp = _path + ".tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(_data, Opts));
            File.Move(tmp, _path, overwrite: true);
            return result;
        }
        finally { _gate.Release(); }
    }
}
