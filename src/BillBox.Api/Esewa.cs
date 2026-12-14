using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public sealed class EsewaOptions
{
    /// <summary>
    /// "Sandbox" (eSewa's UAT environment: test accounts, no real money) or "Production" (real money; needs merchant
    /// credentials from eSewa). There is no mock or test gateway: every payment goes through eSewa.
    /// </summary>
    public string Mode { get; set; } = "Sandbox";
    /// <summary>Default merchant, used for any shop without its own credentials (e.g. EPAYTEST in the sandbox).</summary>
    public string ProductCode { get; set; } = "EPAYTEST";
    public string SecretKey { get; set; } = "";
    public string FormUrl { get; set; } = "";
    public string StatusUrl { get; set; } = "";
}

/// <summary>An eSewa ePay merchant: payments go to this account (the shop's own, so IRD sees the shop as the seller).</summary>
public sealed record EsewaMerchant(string ProductCode, string SecretKey);

public sealed record EsewaCallback(string TransactionUuid, string Status, string TotalAmount, string? TransactionCode);

/// <summary>What a payment gateway reported about one transaction.</summary>
public sealed record GatewayResult(string Status, string? RefId, string? TransactionCode, string? Raw);

/// <summary>eSewa ePay v2: signs checkout forms, verifies redirect payloads, and confirms with the status API.</summary>
public sealed class EsewaService(HttpClient http, IOptions<EsewaOptions> options, IOptions<PrizeOptions> prize, ILogger<EsewaService> log)
{
    private readonly EsewaOptions _o = options.Value;

    public string Mode => string.Equals(_o.Mode, "Production", StringComparison.OrdinalIgnoreCase) ? "Production" : "Sandbox";
    public bool Configured => !string.IsNullOrWhiteSpace(_o.FormUrl) && !string.IsNullOrWhiteSpace(_o.StatusUrl);

    public static string Amount(decimal amount) => amount.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The shop's own merchant credentials, or the default merchant when the shop has none configured.</summary>
    public EsewaMerchant MerchantFor(string? merchantId)
    {
        var m = prize.Value.Merchants.FirstOrDefault(x => x.Id == merchantId);
        return !string.IsNullOrWhiteSpace(m?.EsewaProductCode) && !string.IsNullOrWhiteSpace(m.EsewaSecretKey)
            ? new EsewaMerchant(m.EsewaProductCode!, m.EsewaSecretKey!)
            : new EsewaMerchant(_o.ProductCode, _o.SecretKey);
    }

    private static string Sign(string secret, string message)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
    }

    private static bool SameSignature(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>Where the checkout form is posted (eSewa's sandbox or production checkout).</summary>
    public string FormUrl => _o.FormUrl;

    public Dictionary<string, string> BuildCheckoutForm(Payment p, EsewaMerchant m, string baseUrl)
    {
        var total = Amount(p.Amount);
        var fields = new Dictionary<string, string>
        {
            ["amount"] = total,
            ["tax_amount"] = "0",
            ["total_amount"] = total,
            ["transaction_uuid"] = p.TransactionUuid,
            ["product_code"] = m.ProductCode,
            ["product_service_charge"] = "0",
            ["product_delivery_charge"] = "0",
            ["success_url"] = $"{baseUrl}/esewa/success",
            ["failure_url"] = $"{baseUrl}/esewa/failure?uuid={Uri.EscapeDataString(p.TransactionUuid)}",
            ["signed_field_names"] = "total_amount,transaction_uuid,product_code",
        };
        fields["signature"] = Sign(m.SecretKey, $"total_amount={total},transaction_uuid={p.TransactionUuid},product_code={m.ProductCode}");
        return fields;
    }

    /// <summary>Reads the transaction uuid from eSewa's base64 "data" payload without trusting it yet.</summary>
    public static string? PeekUuid(string data)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Encoding.UTF8.GetString(Convert.FromBase64String(data.Replace(' ', '+'))));
            return doc is not null && doc.TryGetValue("transaction_uuid", out var v) ? v.ToString() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    /// <summary>Decodes eSewa's success payload and verifies its signature with the paying merchant's secret.</summary>
    public EsewaCallback? ParseCallback(string data, EsewaMerchant m)
    {
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(data.Replace(' ', '+')));
            var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
            if (doc is null) return null;
            string Get(string k) => doc.TryGetValue(k, out var v)
                ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText())
                : "";

            var names = Get("signed_field_names").Split(',', StringSplitOptions.RemoveEmptyEntries);
            var msg = string.Join(",", names.Select(n => $"{n}={Get(n)}"));
            if (names.Length == 0 || !SameSignature(Sign(m.SecretKey, msg), Get("signature")))
            {
                log.LogWarning("eSewa callback signature mismatch for {Uuid}", Get("transaction_uuid"));
                return null;
            }
            return new EsewaCallback(Get("transaction_uuid"), Get("status"), Get("total_amount"), Get("transaction_code"));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            log.LogWarning(ex, "Could not decode eSewa callback");
            return null;
        }
    }

    /// <summary>Server-to-server confirmation with eSewa's status API. A redirect alone is never trusted.</summary>
    public async Task<GatewayResult> CheckStatusAsync(string transactionUuid, decimal amount, string productCode, CancellationToken ct)
    {
        var url = $"{_o.StatusUrl}?product_code={Uri.EscapeDataString(productCode)}" +
                  $"&total_amount={Amount(amount)}&transaction_uuid={Uri.EscapeDataString(transactionUuid)}";
        try
        {
            var raw = await http.GetStringAsync(url, ct);
            var json = JsonSerializer.Deserialize<JsonElement>(raw);
            var status = json.TryGetProperty("status", out var s) ? s.GetString() ?? "UNKNOWN" : "UNKNOWN";
            var refId = json.TryGetProperty("ref_id", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            return new GatewayResult(status, refId, null, raw.Length > 4000 ? raw[..4000] : raw);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogError(ex, "eSewa status check failed for {Uuid}", transactionUuid);
            return new GatewayResult("UNKNOWN", null, null, $"{{\"error\":\"{ex.GetType().Name}\"}}");
        }
    }
}
