using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public sealed class KhaltiOptions
{
    /// <summary>"Sandbox" (dev.khalti.com, test accounts) or "Production".</summary>
    public string Mode { get; set; } = "Sandbox";
    /// <summary>Merchant live_secret_key from the Khalti merchant dashboard (the sandbox one for Sandbox). Never commit it:
    /// `dotnet user-secrets set Khalti:SecretKey ...` or the Khalti__SecretKey env var.</summary>
    public string? SecretKey { get; set; }
}

/// <summary>
/// Khalti ePayment (KPG-2): initiate → user pays on Khalti's page → Khalti redirects to our return URL → we confirm
/// with the lookup API (a redirect alone is never trusted).
/// ASSUMPTION: A25 — like eSewa ePay, money goes to the merchant whose key signs the request, so for IRD to see the shop
/// as the seller each shop needs its own Khalti merchant key. Until then Khalti is offered only when a key is configured.
/// </summary>
public sealed class KhaltiService(HttpClient http, IOptions<KhaltiOptions> options, ILogger<KhaltiService> log)
{
    private readonly KhaltiOptions _o = options.Value;
    public bool Enabled => !string.IsNullOrWhiteSpace(_o.SecretKey);
    public string Mode => string.Equals(_o.Mode, "Production", StringComparison.OrdinalIgnoreCase) ? "Production" : "Sandbox";
    private string Base => Mode == "Production" ? "https://khalti.com/api/v2/" : "https://dev.khalti.com/api/v2/";

    private HttpRequestMessage Req(string path, object body)
    {
        var r = new HttpRequestMessage(HttpMethod.Post, Base + path) { Content = JsonContent.Create(body) };
        r.Headers.Authorization = new AuthenticationHeaderValue("Key", _o.SecretKey);
        return r;
    }

    /// <summary>Returns (pidx, payment_url) or throws with Khalti's message.</summary>
    public async Task<(string Pidx, string PaymentUrl)> InitiateAsync(Payment p, string baseUrl, CancellationToken ct)
    {
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(Req("epayment/initiate/", new
        {
            return_url = $"{baseUrl}/khalti/return",
            website_url = baseUrl,
            amount = (long)decimal.Round(p.Amount * 100),   // paisa
            purchase_order_id = p.TransactionUuid,
            purchase_order_name = $"BillBox: {p.MerchantName}",
            }), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning(ex, "Khalti unreachable");
            throw new InvalidOperationException("Couldn't reach Khalti. Check the internet connection and try again.");
        }
        using var _ = res;
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            log.LogWarning("Khalti initiate failed {Status}", (int)res.StatusCode);
            throw new InvalidOperationException("Khalti didn't accept the payment request.");
        }
        var j = JsonSerializer.Deserialize<JsonElement>(raw);
        return (j.GetProperty("pidx").GetString()!, j.GetProperty("payment_url").GetString()!);
    }

    /// <summary>Lookup API → our gateway result. Completed is the only success.</summary>
    public async Task<GatewayResult> LookupAsync(string pidx, decimal expectedAmount, CancellationToken ct)
    {
        try
        {
            using var res = await http.SendAsync(Req("epayment/lookup/", new { pidx }), ct);
            var raw = await res.Content.ReadAsStringAsync(ct);
            var j = JsonSerializer.Deserialize<JsonElement>(raw);
            var status = j.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
            var txn = j.TryGetProperty("transaction_id", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            var total = j.TryGetProperty("total_amount", out var a) && a.TryGetInt64(out var paisa) ? paisa : -1;
            var mapped = status switch
            {
                "Completed" when total == (long)decimal.Round(expectedAmount * 100) => "COMPLETE",
                "Completed" => "AMOUNT_MISMATCH",
                "Pending" or "Initiated" => "PENDING",
                "User canceled" => "CANCELED",
                "Expired" => "EXPIRED",
                "Refunded" or "Partially Refunded" => "REFUNDED",
                _ => "UNKNOWN",
            };
            return new GatewayResult(mapped, txn, txn, raw.Length > 4000 ? raw[..4000] : raw);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogError(ex, "Khalti lookup failed");
            return new GatewayResult("UNKNOWN", null, null, $"{{\"error\":\"{ex.GetType().Name}\"}}");
        }
    }
}
