using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace BillBox.Api;

public static class EntryEndpoints
{
    public static void MapEntries(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // Home screen: everything the loop produced for this user, newest first.
        api.MapGet("/feed", async (ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            return await store.ReadAsync(d =>
            {
                var receipts = d.Receipts.Where(r => r.UserId == uid).ToDictionary(r => r.Id);
                var entries = d.Entries.Where(e => e.UserId == uid).ToDictionary(e => e.Id);
                var paid = d.Payments.Where(p => p.UserId == uid && p.Status == PaymentStatus.Completed).Select(p => new FeedItem(
                    "payment", p.Id, p.MerchantName, p.SellerPan, p.Amount, p.PaidAt ?? p.CreatedAt, "esewa", p.Gateway, p.RefId,
                    p.ReceiptId is not null ? "saved" : p.NoBill ? "no-bill" : "pending",
                    p.ReceiptId is not null && receipts.TryGetValue(p.ReceiptId, out var r) ? ReceiptDto.From(r) : null,
                    p.EntryId is not null && entries.TryGetValue(p.EntryId, out var e) ? EntryDto.From(e) : null));
                var uploads = receipts.Values.Where(r => r.PaymentId is null).Select(r => new FeedItem(
                    "receipt", r.Id, r.MerchantName, r.SellerPan, r.Amount, r.CreatedAt, r.PayMethod, null, null, "saved",
                    ReceiptDto.From(r), entries.Values.FirstOrDefault(e => e.ReceiptId == r.Id) is { } e ? EntryDto.From(e) : null));
                return paid.Concat(uploads).OrderByDescending(i => i.At).ToList();
            });
        });

        // Draws screen: grouped by draw period, current period first.
        api.MapGet("/entries", async (ClaimsPrincipal user, JsonStore store, DrawCalendar cal, IOptions<PrizeOptions> prize) =>
        {
            var uid = user.UserId();
            var current = cal.For(DrawCalendar.TodayInNepal());
            var periods = await store.ReadAsync(d => d.Entries.Where(e => e.UserId == uid)
                .GroupBy(e => (e.PeriodStart, e.PeriodEnd, e.DrawDate, e.DrawDateApproximate))
                .OrderByDescending(g => g.Key.PeriodStart)
                .Select(g => new
                {
                    start = g.Key.PeriodStart, end = g.Key.PeriodEnd, drawDate = g.Key.DrawDate, approximate = g.Key.DrawDateApproximate,
                    isCurrent = g.Key.PeriodStart == current.Start,
                    entered = g.Count(e => e.Status is EntryStatus.Entered or EntryStatus.Won or EntryStatus.Claimed),
                    entries = g.OrderByDescending(e => e.CreatedAt).Select(EntryDto.From).ToList(),
                }).ToList());
            return new
            {
                today = DrawCalendar.TodayInNepal(),
                current = new { current.Start, current.End, current.DrawDate, current.Approximate },
                minimumAmount = prize.Value.MinimumAmount,
                claimWindowDays = prize.Value.ClaimWindowDays,
                periods,
            };
        });

        api.MapGet("/entries/{id}", async (string id, ClaimsPrincipal user, JsonStore store) =>
        {
            var uid = user.UserId();
            return await store.ReadAsync(d => d.Entries.FirstOrDefault(e => e.Id == id && e.UserId == uid) is { } e
                ? Results.Ok(EntryDto.From(e)) : Results.NotFound());
        });

        // Bill paid by cash/card, registered at prize.ird.gov.np → paste the coupon number to complete the entry.
        api.MapPost("/entries/{id}/coupon", (string id, CouponRequest body, ClaimsPrincipal user, JsonStore store) =>
            Update(store, user.UserId(), id, e =>
            {
                var c = body.CouponNo?.Trim() ?? "";
                c = new string(c.Where(char.IsDigit).ToArray());
                // ASSUMPTION: A4 — IRD prize coupons are 12 digits.
                if (c.Length != 12) return "Enter the 12-digit coupon number IRD showed.";
                if (e.Status is not (EntryStatus.NeedsRegistration or EntryStatus.Entered) || e.TicketNo is not null) return "This bill already has a coupon.";
                e.TicketNo = c;
                e.TicketSource = body.Source is "ird-autofill" ? "ird-autofill" : "manual";
                e.Status = EntryStatus.Entered;
                return null;
            }));

        // No public results API: the user checks the published list and marks the entry as won.
        api.MapPost("/entries/{id}/won", (string id, WonRequest body, ClaimsPrincipal user, JsonStore store, IOptions<PrizeOptions> prize) =>
            Update(store, user.UserId(), id, e =>
            {
                if (e.Status is not (EntryStatus.Entered or EntryStatus.Won)) return "Only an entered ticket can win.";
                var announced = body.AnnouncedOn ?? DrawCalendar.TodayInNepal();
                if (announced > DrawCalendar.TodayInNepal()) return "The announcement date can't be in the future.";
                e.Status = EntryStatus.Won;
                e.AnnouncedOn = announced;
                if (body.Tier is "Daily" or "Bumper") e.PrizeTier = body.Tier;
                e.ClaimDeadline = announced.AddDays(prize.Value.ClaimWindowDays);
                return null;
            }));

        api.MapPost("/entries/{id}/checklist", (string id, ChecklistRequest body, ClaimsPrincipal user, JsonStore store) =>
            Update(store, user.UserId(), id, e =>
            {
                if (body.Item is null || !e.Checklist.ContainsKey(body.Item)) return "Unknown checklist item.";
                e.Checklist[body.Item] = body.Done;
                return null;
            }));

        api.MapPost("/entries/{id}/claimed", (string id, ClaimsPrincipal user, JsonStore store) =>
            Update(store, user.UserId(), id, e =>
            {
                if (e.Status != EntryStatus.Won) return "Mark the entry as won first.";
                e.Status = EntryStatus.Claimed;
                e.ClaimedAt = DateTimeOffset.UtcNow;
                return null;
            }));

        // Claim pack: a short-lived signed link, so the PDF can open in the system viewer (no auth header there).
        api.MapPost("/entries/{id}/claim-pack", async (string id, ClaimsPrincipal user, JsonStore store, LinkSigner signer) =>
        {
            var uid = user.UserId();
            var ok = await store.ReadAsync(d => d.Entries.Any(e => e.Id == id && e.UserId == uid && e.Status is EntryStatus.Won or EntryStatus.Claimed));
            if (!ok) return Results.BadRequest(new { error = "The claim pack is available once the ticket is marked as won." });
            return Results.Ok(new { url = signer.Sign($"/claim-pack/{Uri.EscapeDataString(id)}", uid, TimeSpan.FromMinutes(10)) });
        });

        app.MapGet("/claim-pack/{id}", async (string id, string? u, long? exp, string? sig, JsonStore store, LinkSigner signer) =>
        {
            if (u is null || exp is null || sig is null || !signer.Verify($"/claim-pack/{id}", u, exp.Value, sig))
                return Results.Text("This link has expired. Open the claim pack again from BillBox.", statusCode: 403);
            var data = await store.ReadAsync(d =>
            {
                var e = d.Entries.FirstOrDefault(x => x.Id == id && x.UserId == u);
                if (e is null) return null;
                var r = e.ReceiptId is null ? null : d.Receipts.FirstOrDefault(x => x.Id == e.ReceiptId);
                var p = e.PaymentId is null ? null : d.Payments.FirstOrDefault(x => x.Id == e.PaymentId);
                return new ClaimPackData(d.Users.First(x => x.Id == u), e, r, p);
            });
            if (data is null) return Results.NotFound();
            byte[]? image = null;
            if (data.Receipt is { ContentType: "image/jpeg" } rc)
            {
                var path = Path.Combine(store.ReceiptDir, rc.ImageFile);
                if (File.Exists(path)) image = await File.ReadAllBytesAsync(path);
            }
            return Results.File(ClaimPackPdf.Build(data, image), "application/pdf", $"BillBox-claim-{id}.pdf");
        });
    }

    private static async Task<IResult> Update(JsonStore store, string userId, string id, Func<Entry, string?> change) =>
        await store.WriteAsync(d =>
        {
            var e = d.Entries.FirstOrDefault(x => x.Id == id && x.UserId == userId);
            if (e is null) return Results.NotFound();
            var error = change(e);
            return error is null ? Results.Ok(EntryDto.From(e)) : Results.BadRequest(new { error });
        });
}

public sealed record FeedItem(string Kind, string Id, string MerchantName, string SellerPan, decimal Amount, DateTimeOffset At,
    string PayMethod, string? Gateway, string? RefId, string BillState, ReceiptDto? Receipt, EntryDto? Entry);

public sealed record ReceiptDto(string Id, string BillNo, string SellerPan, decimal Amount, string BillDate, string? BillDateBs,
    string PayMethod, bool KeptOriginal, string Sha256, System.Text.Json.JsonElement? Details)
{
    public static ReceiptDto From(Receipt r) =>
        new(r.Id, r.BillNo, r.SellerPan, r.Amount, r.BillDate, r.BillDateBs, r.PayMethod, r.KeptOriginal, r.Sha256, ParseDetails(r.Details));

    private static System.Text.Json.JsonElement? ParseDetails(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json); } catch (System.Text.Json.JsonException) { return null; }
    }
}

public sealed record EntryDto(string Id, string Source, string PayMethod, string? PaymentId, string? ReceiptId, string MerchantName,
    decimal Amount, string? TicketNo, string? TicketSource, string? GatewayRef, string? GatewayName, EntryStatus Status, DateOnly PurchaseDate, DateOnly PeriodStart, DateOnly PeriodEnd,
    DateOnly DrawDate, bool DrawDateApproximate, DateOnly? AnnouncedOn, DateOnly? ClaimDeadline, int? ClaimDaysLeft,
    DateTimeOffset? ClaimedAt, Dictionary<string, bool> Checklist)
{
    public static EntryDto From(Entry e) => new(e.Id, e.Source, e.PayMethod, e.PaymentId, e.ReceiptId, e.MerchantName, e.Amount,
        e.TicketNo, e.TicketSource, e.GatewayRef, e.GatewayName, e.Status, e.PurchaseDate, e.PeriodStart, e.PeriodEnd, e.DrawDate, e.DrawDateApproximate, e.AnnouncedOn,
        e.ClaimDeadline, e.ClaimDeadline is { } dl ? dl.DayNumber - DrawCalendar.TodayInNepal().DayNumber : null, e.ClaimedAt,
        new Dictionary<string, bool>(e.Checklist));
}

public sealed record ClaimPackData(User User, Entry Entry, Receipt? Receipt, Payment? Payment);
