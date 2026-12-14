using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public static class PaymentEndpoints
{
    public static object Dto(Payment p) => new
    {
        p.Id, p.MerchantId, p.MerchantName, p.SellerPan, p.Amount, Status = p.Status.ToString(), p.CreatedAt, p.PaidAt,
        p.TransactionUuid, p.NoBill, p.ReceiptId, p.EntryId,
        gateway = new
        {
            name = p.Gateway, status = p.GatewayStatus, refId = p.RefId, transactionCode = p.GatewayTransactionCode,
            checkedAt = p.GatewayCheckedAt, raw = p.GatewayRaw
        }
    };

    public const string AppReturn = "billbox://payment";

    /// <summary>Only our own app (deep link) or our own web origins may receive the browser back from the gateway.</summary>
    private static string? SafeReturnUrl(string? url, HttpRequest req)
    {
        if (string.Equals(url, AppReturn, StringComparison.OrdinalIgnoreCase)) return AppReturn;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var local = u.Host == "localhost" && u.Scheme is "capacitor" or "http" or "https" or "ionic";
        var self = u.Scheme == req.Scheme && string.Equals(u.Authority, req.Host.Value, StringComparison.OrdinalIgnoreCase);
        return local || self ? $"{u.Scheme}://{u.Authority}{u.AbsolutePath}" : null;
    }

    /// <summary>Where the browser goes after the gateway: the app (via a small page that deep-links back) or the web app.</summary>
    private static IResult Back(string? returnUrl, string paymentId, string? failure)
    {
        if (returnUrl == AppReturn)
            return Results.Redirect($"/pay/done/{Uri.EscapeDataString(paymentId)}" + (failure is null ? "" : $"?failed={Uri.EscapeDataString(failure)}"));
        var back = returnUrl ?? "/";
        // The React client shows success or failure on its payment screen (#/pay/<id>).
        return Results.Redirect($"{back}#/pay/{Uri.EscapeDataString(paymentId)}");
    }

    private static string Page(string title, string body) => $$"""
        <!DOCTYPE html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{{WebUtility.HtmlEncode(title)}}</title>
        <style>body{font:17px system-ui;margin:0;min-height:100vh;display:grid;place-items:center;background:#f2ede5;color:#1d1a16;text-align:center;padding:24px}
        .c{max-width:360px}a.b,button{display:block;width:100%;padding:15px;border-radius:14px;border:0;font:700 17px system-ui;text-decoration:none;margin-top:14px}
        .ok{background:#c8102e;color:#fff}.g{background:#2e9b4f;color:#fff}.m{color:#6b645a;font-size:14px}
        .ok-ic{width:64px;height:64px;border-radius:50%;background:#e2f3ea;color:#1f7a4d;font-size:34px;line-height:64px;margin:0 auto 10px}
        .spin{width:36px;height:36px;border:4px solid #ddd;border-top-color:#2e9b4f;border-radius:50%;margin:0 auto 14px;animation:s 1s linear infinite}@keyframes s{to{transform:rotate(360deg)} }</style></head><body><div class="c">{{body}}</div></body></html>
        """;

    public static void MapPayments(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapPost("/payments", async (CreatePaymentRequest body, ClaimsPrincipal user, HttpRequest req, JsonStore store,
            EsewaService esewa, KhaltiService khalti, IOptions<PrizeOptions> prize, LinkSigner signer, CancellationToken ct) =>
        {
            var m = prize.Value.Merchants.FirstOrDefault(x => x.Id == body.MerchantId);
            var gateway = (body.Gateway ?? "esewa").ToLowerInvariant();
            var errors = new Dictionary<string, string[]>();
            if (m is null) errors["merchantId"] = ["Pick a shop."];
            if (body.Amount < 10 || body.Amount > 1_000_000) errors["amount"] = ["Amount must be between Rs 10 and Rs 10,00,000."];
            if (gateway is not ("esewa" or "khalti")) errors["gateway"] = ["Choose eSewa or Khalti."];
            else if (gateway == "khalti" && !khalti.Enabled) errors["gateway"] = ["Khalti isn't set up on this server yet."];
            else if (gateway == "esewa" && !esewa.Configured) errors["gateway"] = ["eSewa isn't set up on this server yet."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var p = new Payment
            {
                Id = Ids.New("PAY"), UserId = user.UserId(), MerchantId = m!.Id, MerchantName = m.Name, SellerPan = m.Pan,
                Amount = decimal.Round(body.Amount, 2), TransactionUuid = Ids.New("BB"), CreatedAt = DateTimeOffset.UtcNow,
                Gateway = gateway, ReturnUrl = SafeReturnUrl(body.ReturnUrl, req),
                EsewaProductCode = gateway == "esewa" ? esewa.MerchantFor(m.Id).ProductCode : null,
            };
            string launchUrl;
            if (gateway == "khalti")
            {
                try
                {
                    var (pidx, url) = await khalti.InitiateAsync(p, $"{req.Scheme}://{req.Host}", ct);
                    p.GatewaySessionId = pidx; launchUrl = url;
                }
                catch (InvalidOperationException ex) { return Results.Json(new { error = ex.Message }, statusCode: 502); }
            }
            // eSewa: the app opens this signed page in an in-app browser; it auto-posts the signed checkout form to eSewa.
            else launchUrl = signer.Sign($"/pay/{Uri.EscapeDataString(p.Id)}/start", p.UserId, TimeSpan.FromMinutes(15));
            await store.WriteAsync(d => { d.Payments.Add(p); return 0; });
            return Results.Ok(new { id = p.Id, gateway, launchUrl });
        });

        // Which gateways the app can offer.
        api.MapGet("/gateways", (EsewaService esewa, KhaltiService khalti) => new[]
        {
            new { id = "esewa", name = "eSewa", enabled = esewa.Configured, mode = esewa.Mode },
            new { id = "khalti", name = "Khalti", enabled = khalti.Enabled, mode = khalti.Mode },
        });

        api.MapGet("/payments/{id}", async (string id, ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            return await store.ReadAsync(d => d.Payments.FirstOrDefault(p => p.Id == id && p.UserId == uid) is { } p
                ? Results.Ok(Dto(p)) : Results.NotFound());
        });

        // Ask the gateway again (e.g. the first status check timed out, or to refresh the transaction details).
        api.MapPost("/payments/{id}/verify", async (string id, ClaimsPrincipal user, JsonStore store, EsewaService esewa, KhaltiService khalti,
            DrawCalendar cal, IOptions<PrizeOptions> prize, IOptions<ReminderOptions> rem, CancellationToken ct) =>
        {
            var uid = user.UserId();
            var snap = await store.ReadAsync(d => d.Payments.FirstOrDefault(p => p.Id == id && p.UserId == uid) is { } p
                ? new { p.Id, p.TransactionUuid, p.Amount, p.Gateway, p.GatewaySessionId, p.Status, p.MerchantId, p.EsewaProductCode } : null);
            if (snap is null) return Results.NotFound();

            var result = snap.Gateway == "khalti"
                ? await khalti.LookupAsync(snap.GatewaySessionId ?? "", snap.Amount, ct)
                : await esewa.CheckStatusAsync(snap.TransactionUuid, snap.Amount, snap.EsewaProductCode ?? esewa.MerchantFor(snap.MerchantId).ProductCode, ct);
            var payment = await store.WriteAsync(d =>
            {
                Loop.ApplyGatewayResult(d, snap.Id, result, cal, prize.Value, rem.Value);
                return Dto(d.Payments.First(p => p.Id == snap.Id));
            });
            return Results.Ok(payment);
        });

        api.MapGet("/payments/{id}/reminders", async (string id, ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            return await store.ReadAsync(d =>
            {
                var p = d.Payments.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (p is null) return Results.NotFound();
                return Results.Ok(d.Reminders.Where(r => r.PaymentId == id && r.SentAt is null && r.CancelledAt is null)
                    .OrderBy(r => r.DueAt)
                    .Select(r => new { r.Id, r.Sequence, r.DueAt, merchant = p.MerchantName, amount = p.Amount })
                    .ToList());
            });
        });

        api.MapPost("/payments/{id}/snooze", async (string id, ClaimsPrincipal user, JsonStore store, IOptions<ReminderOptions> ro) =>
        {
            var uid = user.UserId();
            var ok = await store.WriteAsync(d =>
            {
                var p = d.Payments.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (p is null || !p.AwaitingBill) return false;
                var next = d.Reminders.Where(r => r.PaymentId == id).Select(r => r.Sequence).DefaultIfEmpty(0).Max() + 1;
                d.Reminders.Add(new Reminder
                {
                    Id = Ids.New("REM"), UserId = uid, PaymentId = id, Sequence = next,
                    DueAt = DateTimeOffset.UtcNow.AddMinutes(ro.Value.SnoozeMinutes)
                });
                return true;
            });
            return ok ? Results.NoContent() : Results.NotFound();
        });

        api.MapPost("/payments/{id}/no-bill", async (string id, ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            var ok = await store.WriteAsync(d =>
            {
                var p = d.Payments.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (p is null) return false;
                p.NoBill = true;
                Loop.CancelReminders(d, id);
                return true;
            });
            return ok ? Results.NoContent() : Results.NotFound();
        });

        // Polled by the web client while it is open. The native apps schedule reminders on the phone instead.
        api.MapGet("/reminders/due", async (ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            return await store.WriteAsync(d =>
            {
                var now = DateTimeOffset.UtcNow;
                var due = d.Reminders.Where(r => r.UserId == uid && r.SentAt is null && r.CancelledAt is null && r.DueAt <= now).ToList();
                var result = new List<object>();
                foreach (var group in due.GroupBy(r => r.PaymentId))
                {
                    var p = d.Payments.FirstOrDefault(x => x.Id == group.Key);
                    if (p is null || !p.AwaitingBill) { foreach (var r in group) r.CancelledAt = now; continue; }
                    foreach (var r in group) r.SentAt = now;   // collapse missed reminders into one
                    result.Add(new { paymentId = p.Id, sequence = group.Max(r => r.Sequence), merchant = p.MerchantName, amount = p.Amount });
                }
                return result;
            });
        });

        // ---- Browser pages (opened in the in-app browser; no bearer token there) ----

        // Signed launch page: auto-posts the checkout form to eSewa (or the mock page).
        app.MapGet("/pay/{id}/start", async (string id, string? u, long? exp, string? sig, HttpRequest req, JsonStore store,
            EsewaService esewa, LinkSigner signer) =>
        {
            if (u is null || exp is null || sig is null || !signer.Verify($"/pay/{id}/start", u, exp.Value, sig))
                return Results.Content(Page("Link expired", "<h2>This payment link has expired</h2><p class=\"m\">Go back to BillBox and start the payment again.</p>"), "text/html");
            var p = await store.ReadAsync(d => d.Payments.FirstOrDefault(x => x.Id == id && x.UserId == u));
            if (p is null) return Results.NotFound();
            if (p.Status != PaymentStatus.Initiated) return Back(p.ReturnUrl, p.Id, p.Status == PaymentStatus.Completed ? null : "cancelled");

            var baseUrl = $"{req.Scheme}://{req.Host}";
            var fields = esewa.BuildCheckoutForm(p, esewa.MerchantFor(p.MerchantId), baseUrl);
            Func<string?, string?> e = WebUtility.HtmlEncode;
            var inputs = string.Concat(fields.Select(f => $"<input type=\"hidden\" name=\"{e(f.Key)}\" value=\"{e(f.Value)}\">"));
            return Results.Content(Page("Opening eSewa", $$"""
                <div class="spin"></div><h2>Opening eSewa…</h2><p class="m">Paying Rs {{e(EsewaService.Amount(p.Amount))}} to {{e(p.MerchantName)}}</p>
                <form id="f" method="POST" action="{{e(esewa.FormUrl)}}">{{inputs}}<button class="g" type="submit">Continue to eSewa</button></form>
                <script>document.getElementById('f').submit();</script>
                """), "text/html");
        });

        // After the gateway, inside the in-app browser: hand control back to the app.
        app.MapGet("/pay/done/{id}", (string id, string? failed) =>
        {
            Func<string?, string?> e = WebUtility.HtmlEncode;
            var link = $"{AppReturn}/{Uri.EscapeDataString(id)}";
            var body = failed is null
                ? "<div class=\"ok-ic\">✓</div><h2>Payment complete</h2><p class=\"m\">Confirmed with the payment provider. Taking you back to BillBox…</p>"
                : $"<h2>Payment not completed</h2><p class=\"m\">{e(failed)}</p>";
            return Results.Content(Page("BillBox", body + $"<a class=\"b ok\" href=\"{e(link)}\">Back to BillBox</a><script>setTimeout(function(){{location.href='{link}'}},600)</script>"), "text/html");
        });

        app.MapGet("/esewa/success", async (string? data, JsonStore store, EsewaService esewa, DrawCalendar cal,
            IOptions<PrizeOptions> prize, IOptions<ReminderOptions> rem, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(data)) return Results.Redirect("/#failed/missing-data");
            var uuid = EsewaService.PeekUuid(data);
            var snap = uuid is null ? null : await store.ReadAsync(d => d.Payments.FirstOrDefault(p => p.TransactionUuid == uuid) is { } p
                ? new { p.Id, p.Status, p.Amount, p.TransactionUuid, p.ReturnUrl, p.MerchantId, p.EsewaProductCode } : null);
            if (snap is null) return Results.Redirect("/#failed/unknown-transaction");

            var merchant = esewa.MerchantFor(snap.MerchantId);
            var cb = esewa.ParseCallback(data, merchant);
            if (cb is null) return Back(snap.ReturnUrl, snap.Id, "bad-signature");
            if (snap.Status == PaymentStatus.Completed) return Back(snap.ReturnUrl, snap.Id, null);

            var verdict = await esewa.CheckStatusAsync(snap.TransactionUuid, snap.Amount, snap.EsewaProductCode ?? merchant.ProductCode, ct);
            verdict = verdict with { TransactionCode = verdict.TransactionCode ?? cb.TransactionCode };
            var paidId = await store.WriteAsync(d => Loop.ApplyGatewayResult(d, snap.Id, verdict, cal, prize.Value, rem.Value));
            return Back(snap.ReturnUrl, snap.Id, paidId is null ? verdict.Status.ToLowerInvariant() : null);
        });

        app.MapGet("/esewa/failure", async (string? uuid, JsonStore store) =>
        {
            if (string.IsNullOrEmpty(uuid)) return Results.Redirect("/#failed/cancelled");
            var r = await store.WriteAsync(d =>
            {
                var p = d.Payments.FirstOrDefault(x => x.TransactionUuid == uuid);
                if (p is null) return null;
                if (p.Status == PaymentStatus.Initiated) { p.Status = PaymentStatus.Failed; p.GatewayStatus = "CANCELED"; }
                return new { p.Id, p.ReturnUrl };
            });
            return r is null ? Results.Redirect("/#failed/cancelled") : Back(r.ReturnUrl, r.Id, "cancelled");
        });

        // Khalti sends the browser back here with ?pidx=…&status=…; confirm with the lookup API before trusting it.
        app.MapGet("/khalti/return", async (string? pidx, string? purchase_order_id, JsonStore store, KhaltiService khalti, DrawCalendar cal,
            IOptions<PrizeOptions> prize, IOptions<ReminderOptions> rem, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(pidx)) return Results.Redirect("/");
            var snap = await store.ReadAsync(d => d.Payments.FirstOrDefault(p => p.Gateway == "khalti" && p.GatewaySessionId == pidx) is { } p
                ? new { p.Id, p.Amount, p.ReturnUrl, p.Status, p.TransactionUuid } : null);
            if (snap is null || (purchase_order_id is not null && purchase_order_id != snap.TransactionUuid)) return Results.Redirect("/");
            if (snap.Status == PaymentStatus.Completed) return Back(snap.ReturnUrl, snap.Id, null);
            var verdict = await khalti.LookupAsync(pidx, snap.Amount, ct);
            var paidId = await store.WriteAsync(d => Loop.ApplyGatewayResult(d, snap.Id, verdict, cal, prize.Value, rem.Value));
            return Back(snap.ReturnUrl, snap.Id, paidId is null ? verdict.Status.ToLowerInvariant() : null);
        });
    }
}
