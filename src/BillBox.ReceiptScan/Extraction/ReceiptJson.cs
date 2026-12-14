using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BillBox.ReceiptScan.Models;

namespace BillBox.ReceiptScan.Extraction;

public static partial class ReceiptJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Parse a model reply into a receipt. Throws <see cref="JsonException"/> if there is no usable JSON.</summary>
    public static ExtractedReceipt Parse(string modelReply)
    {
        var json = ExtractJsonObject(modelReply)
                   ?? throw new JsonException("Model reply contained no JSON object.");
        return JsonSerializer.Deserialize<ExtractedReceipt>(json, Options)
               ?? throw new JsonException("Model reply deserialized to null.");
    }

    public static ReceiptLayout ParseLayout(string modelReply)
    {
        var json = ExtractJsonObject(modelReply)
                   ?? throw new JsonException("Model reply contained no JSON object.");
        var layout = JsonSerializer.Deserialize<ReceiptLayout>(json, Options)
                     ?? throw new JsonException("Model reply deserialized to null.");
        if (string.IsNullOrWhiteSpace(layout.Title)) throw new JsonException("Layout has no title.");
        layout.Theme ??= new LayoutTheme();
        layout.Labels = (layout.Labels ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                                                 .ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
        layout.Terms = (layout.Terms ?? new()).Select(t => LeadingNumber().Replace(t, "").Trim()).Where(t => t.Length > 0).ToList();
        layout.Phones = (layout.Phones ?? new()).Select(Normalization.NepaliText.DigitsOnly).OfType<string>().ToList();
        layout.HeaderLines ??= new();
        layout.FooterLines ??= new();
        layout.ExtraLabels = (layout.ExtraLabels ?? new()).Select(l => l.Trim().TrimEnd(':', '.', ' ')).Where(l => l.Length > 0).Distinct().ToList();
        if (!HexColor().IsMatch(layout.Theme.Primary ?? "")) layout.Theme.Primary = "#8B1E52";
        if (!HexColor().IsMatch(layout.Theme.Paper ?? "")) layout.Theme.Paper = "#FBE4EE";
        return layout;
    }

    [GeneratedRegex(@"^\s*[\d०-९]+\s*[.)।]\s*")]
    private static partial Regex LeadingNumber();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    /// <summary>
    /// Pulls the first balanced {...} out of a reply, ignoring &lt;think&gt; blocks
    /// (reasoning models) and ```json fences.
    /// </summary>
    public static string? ExtractJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = ThinkBlock().Replace(raw, "");

        var start = s.IndexOf('{');
        if (start < 0) return null;

        int depth = 0;
        bool inString = false, escaped = false;
        for (int i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
                continue;
            }
            switch (c)
            {
                case '"': inString = true; break;
                case '{': depth++; break;
                case '}':
                    if (--depth == 0) return s[start..(i + 1)];
                    break;
            }
        }
        return null;
    }

    [GeneratedRegex("<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlock();
}
