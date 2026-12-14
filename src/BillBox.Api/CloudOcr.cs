using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public sealed class OcrOptions
{
    /// <summary>
    /// "none" (on-device only), "gemini" (Gemini reads the bill and returns the IRD fields: best for handwritten Nepali),
    /// or "google" (Cloud Vision DOCUMENT_TEXT_DETECTION: text only, parsed on the phone).
    /// </summary>
    public string Provider { get; set; } = "none";
    /// <summary>Never commit keys: `dotnet user-secrets set Ocr:GeminiApiKey ...` / `Ocr:GoogleApiKey`, or Ocr__… env vars.</summary>
    public string? GoogleApiKey { get; set; }
    public string? GeminiApiKey { get; set; }
    /// <summary>Any Gemini model that accepts images. ASSUMPTION: A26 — model names change; check ai.google.dev/gemini-api/docs/models.</summary>
    public string GeminiModel { get; set; } = "gemini-3.5-flash";
    public int DailyLimitPerUser { get; set; } = 40;
}

/// <summary>
/// Optional cloud OCR for bills the phone can't read (handwriting, faint print). The image goes to Google only when
/// the user turns it on in the app; nothing is stored here and the text is never logged.
/// ASSUMPTION: A24 — Cloud Vision DOCUMENT_TEXT_DETECTION reads handwritten and printed Nepali/English bills well enough
/// to prefill; the user still confirms every field.
/// </summary>
public sealed class CloudOcr(HttpClient http, IOptions<OcrOptions> opt)
{
    private readonly ConcurrentDictionary<string, (DateOnly Day, int Count)> _used = new();
    public bool Enabled => opt.Value.Provider switch
    {
        "google" => !string.IsNullOrWhiteSpace(opt.Value.GoogleApiKey),
        "gemini" => !string.IsNullOrWhiteSpace(opt.Value.GeminiApiKey),
        _ => false,
    };
    public string Provider => opt.Value.Provider;

    private const string GeminiPrompt = """
        You read shop bills and tax invoices from Nepal: printed or handwritten, in English, Nepali (Devanagari) or both.
        Return ONLY JSON with these keys (null when the bill doesn't show it; never guess):
        {"text": full transcription, line by line, Devanagari digits converted to 0-9,
         "shop": seller/shop name,
         "billNo": bill or invoice number as printed,
         "panPrinted": 9-digit number printed as the SELLER's PAN (पान/प्यान/स्थायी लेखा नं), not the buyer's,
         "vatPrinted": 9-digit number printed as the SELLER's VAT number (भ्याट/मू.अ.कर दर्ता नं), not the buyer's,
         "dateAd": bill date as YYYY-MM-DD if an English (AD) date is printed,
         "dateBs": bill date as YYYY/MM/DD if a Nepali (BS, वि.सं.) date is printed,
         "subTotal": number, "discount": number, "taxable": number, "vat": VAT amount as a number,
         "total": the final billed total (grand total / जम्मा) as a number,
         "paymentMethod": one of "cash","card","qr","wallet","other" or null,
         "items": [{"name": string, "qty": number|null, "rate": number|null, "amount": number}]}
        Numbers are plain decimals without commas or currency.
        """;

    public bool TryTake(string userId)
    {
        var today = DrawCalendar.TodayInNepal();
        var v = _used.AddOrUpdate(userId, (today, 1), (_, x) => x.Day == today ? (today, x.Count + 1) : (today, 1));
        return v.Count <= opt.Value.DailyLimitPerUser;
    }

    private const string GeminiMultiPrompt = """
        The picture may show SEVERAL separate bills (e.g. a scanned page with a few receipts). Read each bill separately.
        Return ONLY JSON: {"bills": [ one object per bill, in reading order ]}, where each object has exactly the keys
        described below. If there is only one bill, return a list with one object. Skip anything that isn't a bill.
        """;

    /// <summary>Text, plus structured fields when the provider can read them directly (Gemini).</summary>
    public async Task<(string Text, JsonElement? Fields)> ReadAsync(byte[] image, CancellationToken ct)
    {
        if (opt.Value.Provider == "gemini") return await ReadGeminiAsync(image, GeminiPrompt, ct);
        return (await ReadVisionAsync(image, ct), null);
    }

    /// <summary>One entry per bill found on the picture. Vision can't separate bills, so it returns one entry.</summary>
    public async Task<List<(string Text, JsonElement? Fields)>> ReadManyAsync(byte[] image, CancellationToken ct)
    {
        if (opt.Value.Provider != "gemini") return [(await ReadVisionAsync(image, ct), null)];
        var (_, root) = await ReadGeminiAsync(image, GeminiMultiPrompt + GeminiPrompt.Replace("Return ONLY JSON with these keys", "Keys for each bill"), ct);
        var list = new List<(string, JsonElement?)>();
        if (root is { } r && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("bills", out var bills) && bills.ValueKind == JsonValueKind.Array)
            foreach (var b in bills.EnumerateArray())
                list.Add((b.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "", b));
        return list;
    }

    private async Task<(string, JsonElement?)> ReadGeminiAsync(byte[] image, string prompt, CancellationToken ct)
    {
        var body = new
        {
            contents = new[] { new { parts = new object[] {
                new { text = prompt },
                new { inline_data = new { mime_type = "image/jpeg", data = Convert.ToBase64String(image) } },
            } } },
            generationConfig = new { temperature = 0, responseMimeType = "application/json" },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(opt.Value.GeminiModel)}:generateContent")
        { Content = JsonContent.Create(body) };
        req.Headers.Add("x-goog-api-key", opt.Value.GeminiApiKey);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Gemini failed ({(int)res.StatusCode}).");
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var json = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "{}";
        json = json.Trim().TrimStart('`').Replace("json\n", "").TrimEnd('`');
        var fields = JsonSerializer.Deserialize<JsonElement>(json);
        var text = fields.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        return (text, fields);
    }

    private async Task<string> ReadVisionAsync(byte[] image, CancellationToken ct)
    {
        var body = new
        {
            requests = new[] { new {
                image = new { content = Convert.ToBase64String(image) },
                features = new[] { new { type = "DOCUMENT_TEXT_DETECTION" } },
                imageContext = new { languageHints = new[] { "ne", "en" } },
            } }
        };
        using var res = await http.PostAsJsonAsync($"https://vision.googleapis.com/v1/images:annotate?key={Uri.EscapeDataString(opt.Value.GoogleApiKey!)}", body, ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Cloud OCR failed ({(int)res.StatusCode}).");
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var r = doc.RootElement.GetProperty("responses")[0];
        return r.TryGetProperty("fullTextAnnotation", out var t) && t.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/ocr", async (HttpRequest req, System.Security.Claims.ClaimsPrincipal user, CloudOcr ocr, CancellationToken ct) =>
        {
            if (!ocr.Enabled) return Results.Json(new { error = "Cloud reading isn't set up on this server." }, statusCode: 501);
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Send multipart/form-data." });
            var file = (await req.ReadFormAsync(ct)).Files.GetFile("image");
            if (file is null || file.Length is 0 or > 8 * 1024 * 1024) return Results.BadRequest(new { error = "Send one image under 8 MB." });
            if (!ocr.TryTake(user.UserId())) return Results.Json(new { error = "Daily limit for cloud reading reached. Type the details instead." }, statusCode: 429);
            await using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct);
            try
            {
                if (req.Query["multi"] == "1")
                    return Results.Ok(new { bills = (await ocr.ReadManyAsync(ms.ToArray(), ct)).Select(b => new { text = b.Text, fields = b.Fields }), provider = ocr.Provider });
                var (text, fields) = await ocr.ReadAsync(ms.ToArray(), ct);
                return Results.Ok(new { text, fields, provider = ocr.Provider });
            }
            catch (Exception) { return Results.Json(new { error = "Cloud reading failed. Type the details instead." }, statusCode: 502); }
        }).RequireAuthorization();
    }
}
