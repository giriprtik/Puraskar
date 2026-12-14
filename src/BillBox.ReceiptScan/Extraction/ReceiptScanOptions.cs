using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BillBox.ReceiptScan.Extraction;

public sealed class ReceiptScanOptions
{
    /// <summary>Tried in order. First one that returns valid JSON wins.</summary>
    public List<ProviderOptions> Providers { get; set; } = new();

    /// <summary>Folder of *.json templates. Relative paths resolve against the app's base directory.</summary>
    public string TemplatesPath { get; set; } = "templates";

    public int PerProviderTimeoutSeconds { get; set; } = 60;

    /// <summary>Claude rejects images over 5 MB; resize on the phone to ~2000px long edge, JPEG q≈0.85.</summary>
    public long MaxImageBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Empty = image/jpeg, image/png, image/webp. (Convert iPhone HEIC to JPEG on the device.)</summary>
    public List<string> AllowedMimeTypes { get; set; } = new();

    /// <summary>When the first read is uncertain, ask the next provider and compare PAN, bill no, date and total.</summary>
    public bool SecondOpinionWhenUncertain { get; set; } = true;

    /// <summary>
    /// Folder for scanned bills kept for review and learning (samples/{id}/image.jpg + sample.json).
    /// Relative paths resolve against the folder the service is started from.
    /// </summary>
    public string DataPath { get; set; } = "receipt-data";

    /// <summary>
    /// When to re-read a known shop's bill with its notes and learned examples:
    /// Auto = when the first read has problems, or always once this shop has corrected examples;
    /// OnIssues = only when the first read has problems; Always; Never.
    /// </summary>
    public GuidedReadMode GuidedRead { get; set; } = GuidedReadMode.Auto;

    /// <summary>How many approved bills of the same shop to show the model as worked examples.</summary>
    public int LearnedExamples { get; set; } = 3;

    /// <summary>TranscribeFirst: the model writes out the bill's text before filling fields (usually more accurate on handwriting). Direct: fields only (fewer tokens).</summary>
    public ReadMode ReadMode { get; set; } = ReadMode.TranscribeFirst;

    /// <summary>Ask for the position of PAN, bill no., date and total on the photo (for highlighting and focused re-reads).</summary>
    public bool FieldBoxes { get; set; } = true;

    /// <summary>Re-read a key field on its own when it fails a check or the model was unsure of it.</summary>
    public bool FocusedRereads { get; set; } = true;

    /// <summary>A key field below this confidence gets a focused re-read.</summary>
    public double RereadBelowConfidence { get; set; } = 0.85;

    /// <summary>A critical field below this confidence counts as uncertain.</summary>
    public double UncertainBelowConfidence { get; set; } = 0.8;

    /// <summary>How long a provider is skipped after a 429 with no Retry-After header.</summary>
    public int RateLimitCooldownSeconds { get; set; } = 60;

    internal IReadOnlyList<string> EffectiveMimeTypes =>
        AllowedMimeTypes.Count > 0 ? AllowedMimeTypes : new[] { "image/jpeg", "image/png", "image/webp" };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReadMode { TranscribeFirst, Direct }

/// <summary>Per-scan overrides of <see cref="ReceiptScanOptions"/> (used by the benchmark; null = use the option).</summary>
public sealed record ScanSettings
{
    /// <summary>Use only this provider (no fallback).</summary>
    public string? OnlyProvider { get; init; }
    public ReadMode? ReadMode { get; init; }
    public bool? FieldBoxes { get; init; }
    public bool? FocusedRereads { get; init; }
    public bool? SecondOpinion { get; init; }
    public GuidedReadMode? GuidedRead { get; init; }
    public bool SkipDuplicateCheck { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GuidedReadMode { Auto, OnIssues, Always, Never }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProviderKind { Gemini, Anthropic, OpenAiCompatible }

public sealed partial class ProviderOptions
{
    public string Name { get; set; } = "";
    public ProviderKind Kind { get; set; }
    public bool Enabled { get; set; } = true;
    public string Model { get; set; } = "";

    /// <summary>Literal key. Prefer <see cref="ApiKeyEnv"/>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Environment variable that holds the key, e.g. GEMINI_API_KEY.</summary>
    public string? ApiKeyEnv { get; set; }

    /// <summary>Required for OpenAiCompatible. {ENV_NAME} placeholders are filled from the environment.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Send response_format=json_object (OpenAI-compatible only). Turn off if a provider rejects it.</summary>
    public bool JsonMode { get; set; } = true;

    /// <summary>
    /// Output limit. On thinking models (Gemini 3.x, Kimi K2.x, reasoning models) this also covers the
    /// model's hidden reasoning, so keep it high (8k–16k) or the JSON gets cut off.
    /// </summary>
    public int MaxTokens { get; set; } = 8192;

    /// <summary>Null = provider default. Gemini 3 and Kimi K2 recommend leaving it at 1.0; others use 0.</summary>
    public double? Temperature { get; set; }

    /// <summary>Gemini 3.x only: "minimal", "low", "medium" or "high". Lower = faster, fewer tokens. Null = model default.</summary>
    public string? ThinkingLevel { get; set; }

    public string? ResolveApiKey() =>
        !string.IsNullOrWhiteSpace(ApiKey) ? ApiKey
        : !string.IsNullOrWhiteSpace(ApiKeyEnv) ? NullIfEmpty(Environment.GetEnvironmentVariable(ApiKeyEnv))
        : null;

    public string? ResolveBaseUrl() =>
        BaseUrl is null ? null
        : Placeholder().Replace(BaseUrl, m => Environment.GetEnvironmentVariable(m.Groups[1].Value) ?? m.Value).TrimEnd('/');

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [GeneratedRegex(@"\{([A-Z0-9_]+)\}")]
    private static partial Regex Placeholder();
}
