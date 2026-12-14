using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BillBox.ReceiptScan.Extraction;

public sealed record VisionRequest(byte[] Image, string MimeType, string SystemPrompt, string UserPrompt);

/// <summary>One vision model behind one API. Returns the model's raw text reply.</summary>
public interface IVisionProvider
{
    string Name { get; }
    Task<string> CompleteAsync(VisionRequest request, CancellationToken ct);
}

public sealed class ProviderHttpException(HttpStatusCode status, TimeSpan? retryAfter, string message)
    : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public abstract class HttpVisionProvider(ProviderOptions options, string apiKey, Func<HttpClient> httpClient) : IVisionProvider
{
    protected ProviderOptions Options { get; } = options;
    protected string ApiKey { get; } = apiKey;

    public string Name => Options.Name;

    public abstract Task<string> CompleteAsync(VisionRequest request, CancellationToken ct);

    protected async Task<JsonNode> PostAsync(string url, JsonNode body, Action<HttpRequestHeaders> headers, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        headers(req.Headers);

        using var resp = await httpClient().SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var retry = resp.Headers.RetryAfter?.Delta;
            throw new ProviderHttpException(resp.StatusCode, retry,
                $"{Name}: HTTP {(int)resp.StatusCode} {Truncate(text, 400)}");
        }
        return JsonNode.Parse(text) ?? throw new JsonException($"{Name}: empty response body");
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>Google Gemini generateContent with inline image + JSON response mode.</summary>
public sealed class GeminiVisionProvider(ProviderOptions o, string key, Func<HttpClient> http) : HttpVisionProvider(o, key, http)
{
    public override async Task<string> CompleteAsync(VisionRequest r, CancellationToken ct)
    {
        var baseUrl = Options.ResolveBaseUrl() ?? "https://generativelanguage.googleapis.com/v1beta";
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = r.SystemPrompt }) },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(
                    new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = r.MimeType, ["data"] = Convert.ToBase64String(r.Image) } },
                    new JsonObject { ["text"] = r.UserPrompt })
            }),
            ["generationConfig"] = new JsonObject
            {
                ["maxOutputTokens"] = Options.MaxTokens,
                ["responseMimeType"] = "application/json"
            }
        };
        var gen = body["generationConfig"]!.AsObject();
        if (Options.Temperature is { } t) gen["temperature"] = t;   // Gemini 3: leave at default 1.0 unless needed
        if (!string.IsNullOrWhiteSpace(Options.ThinkingLevel))
            gen["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = Options.ThinkingLevel };

        var json = await PostAsync($"{baseUrl}/models/{Options.Model}:generateContent", body,
            h => h.Add("x-goog-api-key", ApiKey), ct);

        var candidate = json["candidates"]?[0];
        var finish = candidate?["finishReason"]?.GetValue<string>();
        var thoughts = json["usageMetadata"]?["thoughtsTokenCount"]?.ToString() ?? "?";
        var text = string.Concat((candidate?["content"]?["parts"]?.AsArray() ?? new JsonArray())
            .Where(p => p?["thought"]?.GetValue<bool>() != true)          // skip thought summaries if any
            .Select(p => p?["text"]?.GetValue<string>() ?? ""));

        if (candidate is null)
            throw new JsonException($"{Name}: no candidates (blocked?). {json["promptFeedback"]}");
        if (finish == "MAX_TOKENS")
            throw new JsonException($"{Name}: hit MaxTokens ({Options.MaxTokens}) after {thoughts} thinking tokens, so the JSON is cut off. " +
                                    "Raise MaxTokens or set ThinkingLevel to \"low\" for this provider.");
        if (string.IsNullOrWhiteSpace(text))
            throw new JsonException($"{Name}: empty reply (finishReason {finish ?? "none"}, {thoughts} thinking tokens).");
        return text;
    }
}

/// <summary>Anthropic Messages API with a base64 image block.</summary>
public sealed class AnthropicVisionProvider(ProviderOptions o, string key, Func<HttpClient> http) : HttpVisionProvider(o, key, http)
{
    public override async Task<string> CompleteAsync(VisionRequest r, CancellationToken ct)
    {
        var baseUrl = Options.ResolveBaseUrl() ?? "https://api.anthropic.com";
        var body = new JsonObject
        {
            ["model"] = Options.Model,
            ["max_tokens"] = Options.MaxTokens,
            ["temperature"] = Options.Temperature ?? 0,
            ["system"] = r.SystemPrompt,
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(
                    new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = r.MimeType, ["data"] = Convert.ToBase64String(r.Image) }
                    },
                    new JsonObject { ["type"] = "text", ["text"] = r.UserPrompt })
            })
        };

        var json = await PostAsync($"{baseUrl}/v1/messages", body, h =>
        {
            h.Add("x-api-key", ApiKey);
            h.Add("anthropic-version", "2023-06-01");
        }, ct);

        var blocks = json["content"]?.AsArray() ?? throw new JsonException($"{Name}: no content");
        return string.Concat(blocks.Where(b => b?["type"]?.GetValue<string>() == "text")
                                   .Select(b => b!["text"]!.GetValue<string>()));
    }
}

/// <summary>
/// Any /chat/completions endpoint with image_url data URIs:
/// OpenRouter, Groq, NVIDIA NIM (integrate.api.nvidia.com), Cloudflare Workers AI (/ai/v1), local vLLM/Ollama.
/// </summary>
public sealed class OpenAiCompatibleVisionProvider(ProviderOptions o, string key, Func<HttpClient> http) : HttpVisionProvider(o, key, http)
{
    public override async Task<string> CompleteAsync(VisionRequest r, CancellationToken ct)
    {
        var baseUrl = Options.ResolveBaseUrl()
                      ?? throw new InvalidOperationException($"{Name}: BaseUrl is required for OpenAiCompatible providers.");
        var body = new JsonObject
        {
            ["model"] = Options.Model,
            ["temperature"] = Options.Temperature ?? 0,
            ["max_tokens"] = Options.MaxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = r.SystemPrompt },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject { ["type"] = "text", ["text"] = r.UserPrompt },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = $"data:{r.MimeType};base64,{Convert.ToBase64String(r.Image)}" }
                        })
                })
        };
        if (Options.JsonMode) body["response_format"] = new JsonObject { ["type"] = "json_object" };

        var json = await PostAsync($"{baseUrl}/chat/completions", body,
            h => h.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey), ct);

        var choice = json["choices"]?[0];
        var content = choice?["message"]?["content"]?.GetValue<string>();
        var finish = choice?["finish_reason"]?.GetValue<string>();
        if (finish == "length" && (content is null || !content.TrimEnd().EndsWith('}')))
            throw new JsonException($"{Name}: hit max_tokens ({Options.MaxTokens}) before the JSON finished. Raise MaxTokens for this provider.");
        if (string.IsNullOrWhiteSpace(content))
            throw new JsonException($"{Name}: empty reply (finish_reason {finish ?? "none"}).");
        return content;
    }
}

public static class VisionProviderFactory
{
    /// <summary>Builds enabled providers that have a key. Ones without a key are reported via <paramref name="skipped"/>.</summary>
    public static IReadOnlyList<IVisionProvider> Create(ReceiptScanOptions options, Func<HttpClient> http, Action<string>? skipped = null)
    {
        var list = new List<IVisionProvider>();
        foreach (var p in options.Providers.Where(p => p.Enabled))
        {
            var key = p.ResolveApiKey();
            if (key is null) { skipped?.Invoke($"{p.Name}: no API key (set {p.ApiKeyEnv ?? "ApiKey"})"); continue; }
            if (string.IsNullOrWhiteSpace(p.Model)) { skipped?.Invoke($"{p.Name}: no Model configured"); continue; }

            list.Add(p.Kind switch
            {
                ProviderKind.Gemini => new GeminiVisionProvider(p, key, http),
                ProviderKind.Anthropic => new AnthropicVisionProvider(p, key, http),
                ProviderKind.OpenAiCompatible => new OpenAiCompatibleVisionProvider(p, key, http),
                _ => throw new NotSupportedException(p.Kind.ToString())
            });
        }
        return list;
    }
}
