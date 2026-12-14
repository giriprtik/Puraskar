using System.Security.Claims;
using System.Text.Json;
using BillBox.ReceiptScan;
using BillBox.ReceiptScan.Extraction;
using BillBox.ReceiptScan.Models;

namespace BillBox.Api;

/// <summary>
/// The Receipt Digitizer reader (src/BillBox.ReceiptScan), running inside BillBox:
/// photo → vision model (Gemini first, then the other configured providers) → normalised fields → shop template →
/// checks → status (Verified / NeedsReview / Rejected). The app shows every field for the user to confirm.
/// </summary>
public static class ScanEndpoints
{
    public static void MapScan(this WebApplication app)
    {
        var api = app.MapGroup("/api/scan").RequireAuthorization();

        api.MapGet("/status", (VisionProviderChain chain) => new { enabled = chain.ProviderNames.Count > 0, providers = chain.ProviderNames });

        // multipart/form-data: "image" (JPEG/PNG/WebP, ≤ 5 MB after the app shrinks it)
        api.MapPost("/", async (HttpRequest req, ReceiptScanService scanner, VisionProviderChain chain, CancellationToken ct) =>
        {
            if (chain.ProviderNames.Count == 0)
                return Results.Json(new { error = "No reading service is set up on the server. Add a Gemini key (see README)." }, statusCode: 501);
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Send multipart/form-data." });
            var file = (await req.ReadFormAsync(ct)).Files.GetFile("image");
            if (file is null || file.Length is 0 or > 8 * 1024 * 1024) return Results.BadRequest(new { error = "Send one image under 8 MB." });
            await using var ms = new MemoryStream(); await file.CopyToAsync(ms, ct);
            try { return Results.Ok(await scanner.ScanAsync(ms.ToArray(), string.IsNullOrEmpty(file.ContentType) ? "image/jpeg" : file.ContentType, ct)); }
            catch (AllProvidersFailedException ex) when (ex.Message.Contains("429") || ex.Message.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            {
                app.Logger.LogWarning("Receipt scan: every provider is rate limited");
                return Results.Json(new { error = "The AI reader has hit its free limit for now. Try again in about a minute, or add another key (see README).", retryAfterSeconds = 60 }, statusCode: 429);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                app.Logger.LogWarning(ex, "Receipt scan failed");
                return Results.Json(new { error = "The bill couldn't be read right now. Check the photo, or type the details." }, statusCode: 502);
            }
        }).DisableAntiforgery();

        // Re-check after the user corrected fields: status, problems, fingerprint.
        api.MapPost("/revalidate", (RevalidateBody body, ReceiptDigitizer digitizer) =>
            Results.Ok(digitizer.Revalidate(body.Receipt, body.EditedFields ?? [])));
    }

    public sealed record RevalidateBody(ExtractedReceipt Receipt, List<string>? EditedFields);

    /// <summary>Keeps the details JSON only if it parses and is a sensible size (never trust the client blindly).</summary>
    public static string? CleanDetails(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 64 * 1024) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(json).ValueKind == JsonValueKind.Object ? json : null; }
        catch (JsonException) { return null; }
    }
}

/// <summary>"Is this bill already saved?" for the receipt reader, answered from BillBox's own store.</summary>
public sealed class StoreDuplicateCheck(JsonStore store) : IReceiptDuplicateStore
{
    public Task<bool> IsDuplicateAsync(string imageSha256, string? fingerprint, CancellationToken ct) =>
        store.ReadAsync(d => d.Receipts.Any(r => r.Sha256 == imageSha256 || (fingerprint != null && r.Fingerprint == fingerprint)));

    // Saving the bill in BillBox is the remembering.
    public Task RememberAsync(string imageSha256, string? fingerprint, CancellationToken ct) => Task.CompletedTask;
}
