using System.Security.Claims;
using System.Text.Json;
using BillBox.Lottery;
using Claim = BillBox.Lottery.Claim;

namespace BillBox.Api;

/// <summary>
/// IRD programme rules over HTTP. The rules live in BillBox.Lottery; this file only maps the stored
/// Receipt / Entry / User onto <see cref="BillEntry"/>, <see cref="Coupon"/> and <see cref="Claim"/> and back.
/// </summary>
public static class LotteryEndpoints
{
    public static void MapLottery(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/lottery/prizes", () => new
        {
            minimumAmountExclusive = LotteryConstants.MinimumAmountExclusive,
            claimWindowDays = LotteryConstants.ClaimWindowDays,
            windfallTaxRate = LotteryConstants.WindfallTaxRate,
            tiers = new[] { PrizeTable.Daily, PrizeTable.Bumper },
        });

        // The cycle that's open now (Nepal time) and the next ones: registration close, draw date, prize counts.
        api.MapGet("/lottery/cycles", (int? count, DrawCalendar cal) =>
            cal.Cycles is { } f ? Results.Ok(f.From(DateTimeOffset.UtcNow, Math.Clamp(count ?? 4, 1, 24)).Select(CycleDto.From))
                : Results.Problem("The Nepali calendar table (bs-calendar.json) is missing.", statusCode: 503));

        // Every rule for one saved bill: eligibility, channel, draw window and (for cash) the IRD form fields.
        api.MapGet("/entries/{id}/rules", async (string id, ClaimsPrincipal user, JsonStore store, DrawCalendar cal) =>
        {
            var uid = user.UserId();
            var now = DateTimeOffset.UtcNow;
            var result = await store.ReadAsync(d =>
            {
                var e = d.Entries.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (e is null) return null;
                var r = e.ReceiptId is null ? null : d.Receipts.FirstOrDefault(x => x.Id == e.ReceiptId);
                var bill = ToBillEntry(e, r, d.Users.FirstOrDefault(u => u.Id == uid), now);
                var keys = OtherBillKeys(d, r?.Id, cal.Calendar);
                var ctx = new RuleContext
                {
                    Now = now, Calendar = cal.Calendar, Cycles = cal.Cycles,
                    IsDuplicate = k => keys.Any(x => x.Key == k),
                    HasDigitalEnrolment = k => keys.Any(x => x.Key == k && x.Digital),
                };
                // The bill decides eligibility. For a cash bill without a coupon, the IRD form's payer fields are
                // reported apart ("before you register"), since they come from the profile, not the bill.
                var report = BillEntryRules.Evaluate(bill, ctx);
                var form = bill.Channel == EntryChannel.Cash && e.TicketNo is null
                    ? CashRegistrationRules.Evaluate(ToBillEntry(e, r, d.Users.FirstOrDefault(u => u.Id == uid), now), ctx)
                        .Results.Where(x => x.Code.StartsWith("P0", StringComparison.Ordinal)).ToList()
                    : new List<RuleResult>();
                var cycle = bill.DrawCycleId is { } cid ? cal.Cycles?.ById(cid, now) : bill.BillDateAd is { } ad ? cal.Cycles?.For(ad, now) : null;
                return new
                {
                    channel = bill.Channel.ToString(), instrument = bill.Instrument.ToString(), status = bill.Status.ToString(),
                    passed = report.Passed, duplicateKey = bill.DuplicateKey,
                    cycle = cycle is null ? null : CycleDto.From(cycle),
                    results = report.Results,
                    formResults = form,
                };
            });
            return result is null ? Results.NotFound() : Results.Ok(result);
        });

        // Claim pre-check: the fields of IRD's claim form plus the bill photo. Nothing here is stored;
        // the bank account number is checked and dropped (only its last four digits are echoed back).
        api.MapPost("/entries/{id}/claim/check", async (string id, HttpRequest req, ClaimsPrincipal user, JsonStore store, DrawCalendar cal) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { error = "Send the claim as a form (multipart/form-data)." });
            var form = await req.ReadFormAsync();
            var uid = user.UserId();
            var now = DateTimeOffset.UtcNow;
            var file = form.Files.GetFile("billImage");
            byte[]? header = null;
            if (file is not null) { header = new byte[16]; await using var s = file.OpenReadStream(); var n = await s.ReadAsync(header); Array.Resize(ref header, n); }

            var outcome = await store.ReadAsync(d =>
            {
                var e = d.Entries.FirstOrDefault(x => x.Id == id && x.UserId == uid);
                if (e is null) return null;
                var r = e.ReceiptId is null ? null : d.Receipts.FirstOrDefault(x => x.Id == e.ReceiptId);
                var bill = ToBillEntry(e, r, d.Users.FirstOrDefault(u => u.Id == uid), now);
                BillEntryRules.Evaluate(bill, new RuleContext { Now = now, Calendar = cal.Calendar });   // normalises PAN, dates, channel
                var coupon = new Coupon
                {
                    Code = e.TicketNo ?? "", BillEntryId = bill.Id, DrawCycleId = bill.DrawCycleId ?? "",
                    Source = bill.Channel == EntryChannel.Cash ? CouponSource.IrdPortal : CouponSource.PspAuto,
                    Status = e.Status switch { EntryStatus.Won => CouponStatus.Won, EntryStatus.Claimed => CouponStatus.Claimed, _ => CouponStatus.Active },
                    WonTier = Enum.TryParse<PrizeTier>(form["tier"].ToString(), true, out var t) ? t
                        : Enum.TryParse<PrizeTier>(e.PrizeTier, out var t2) ? t2
                        : e.Status is EntryStatus.Won or EntryStatus.Claimed ? PrizeTier.Daily : (PrizeTier?)null,
                };
                var cycle = (bill.BillDateAd is { } ad ? cal.Cycles?.For(ad, now) : null)
                    ?? new DrawCycle { Id = "unknown", StartAd = e.PeriodStart, EndAd = e.PeriodEnd, DrawDate = e.DrawDate };
                cycle.AnnouncedOn = e.AnnouncedOn ?? cycle.AnnouncedOn;
                var claim = new Claim
                {
                    UserId = uid, CouponId = coupon.Id,
                    CouponCode = form["couponCode"].ToString() is { Length: > 0 } cc ? cc : coupon.Code,
                    SellerPan = form["sellerPan"].ToString() is { Length: > 0 } sp ? sp : bill.SellerPan,
                    Amount = EdgeCases.ParseAmount(form["amount"].ToString()) ?? bill.TotalAmount ?? 0,
                    ClaimantName = form["name"].ToString(), ClaimantAddress = form["address"].ToString(), ClaimantPhone = form["phone"].ToString(),
                    PersonalPan = form["personalPan"].ToString(), PersonalPanIsBusiness = form["personalPanIsBusiness"] == "true" ? true : null,
                    BankName = form["bankName"].ToString(), BankBranch = form["bankBranch"].ToString(), BankAccountNumber = form["bankAccount"].ToString(),
                    BillImageBytes = file?.Length, BillImageContentType = file?.ContentType, BillImageHeader = header,
                    HasOriginalBill = form["hasOriginalBill"] == "true", HasPanCard = form["hasPanCard"] == "true",
                    IdDocument = Enum.TryParse<IdDocumentKind>(form["idDocument"].ToString(), true, out var idk) ? idk : null,
                    IroOffice = form["iroOffice"].ToString(),
                };
                var report = ClaimRules.Evaluate(claim, coupon, cycle, bill, new RuleContext { Now = now, Calendar = cal.Calendar });
                return new
                {
                    passed = report.Passed, deadline = claim.Deadline,
                    payout = coupon.WonTier is { } tier ? PrizeTable.For(tier) : null,
                    bankAccountLast4 = claim.BankAccountLast4,
                    results = report.Results,
                };
            });
            return outcome is null ? Results.NotFound() : Results.Ok(outcome);
        }).DisableAntiforgery();
    }

    /// <summary>Stored bill → rules entity. Reads the confirmed receipt details (seller, document type, buyer fields) when present.</summary>
    public static BillEntry ToBillEntry(Entry e, Receipt? r, User? u, DateTimeOffset now)
    {
        var details = Parse(r?.Details);
        string? Str(params string[] path)
        {
            if (details is not { } el) return null;
            foreach (var p in path) { if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(p, out el)) return null; }
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ValueKind == JsonValueKind.Number ? el.GetRawText() : null;
        }
        var (ad, bs) = EdgeCases.SortDates(r?.BillDate ?? e.PurchaseDate.ToString("yyyy-MM-dd"), r?.BillDateBs);
        var vatShown = (decimal.TryParse(Str("vat"), System.Globalization.CultureInfo.InvariantCulture, out var vat) && vat > 0) || !string.IsNullOrWhiteSpace(Str("vatPrinted"));

        // Buyer fields arrive as "Other fields" with labels like "Buyer's PAN", "Customer Name", "ग्राहकको नाम".
        string? buyerPan = null, buyerName = null;
        if (details is { } dd && dd.TryGetProperty("extraFields", out var extra) && extra.ValueKind == JsonValueKind.Object)
            foreach (var f in extra.EnumerateObject())
            {
                if (f.Value.ValueKind != JsonValueKind.String) continue;
                var k = f.Name.ToLowerInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(k, "(buyer|purchaser|customer|client|ग्राहक|क्रेता|खरिदकर्ता)")) continue;
                if (k.Contains("pan") || k.Contains("vat") || k.Contains("प्यान")) buyerPan ??= f.Value.GetString();
                else if (k.Contains("name") || k.Contains("नाम")) buyerName ??= f.Value.GetString();
            }

        var sellerName = string.Join(" ", new[] { Str("seller", "name"), Str("seller", "nameNative"), r?.MerchantName ?? e.MerchantName }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        var instrument = EdgeCases.InstrumentOf(r?.PayMethod ?? e.PayMethod);
        return new BillEntry
        {
            UserId = e.UserId,
            Instrument = instrument,
            Channel = EdgeCases.ChannelOf(instrument),
            BillNumber = r?.BillNo ?? "",
            SellerPan = r?.SellerPan ?? "",
            SellerName = sellerName,
            InvoiceKind = details is null ? InvoiceKind.PanInvoice : EdgeCases.InvoiceKindOf(Str("documentType"), vatShown),
            BillDateAd = ad, BillDateBs = bs,
            TotalAmount = r?.Amount ?? e.Amount,
            BuyerPan = buyerPan,
            BuyerIsBusiness = EdgeCases.BuyerLooksBusiness(buyerName, buyerPan),
            PayerName = u?.Name, PayerMobile = u?.Phone,
            PayerAddress = string.IsNullOrWhiteSpace(u?.Address) ? null : new PayerAddress(null, null, u!.Address),
            Status = e.TicketNo is not null ? BillEntryStatus.Registered : BillEntryStatus.Draft,
            CreatedAt = e.CreatedAt,
        };
    }

    /// <summary>Duplicate keys of every other stored bill (all users: one bill gets one coupon, whoever enters it).</summary>
    private static List<(string Key, bool Digital)> OtherBillKeys(StoreData d, string? exceptReceiptId, IBsCalendar? cal) =>
        d.Receipts.Where(x => x.Id != exceptReceiptId).Select(x =>
        {
            var (ad, bs) = EdgeCases.SortDates(x.BillDate, x.BillDateBs);
            bs ??= ad is { } a ? cal?.ToBs(a) : null;
            var pan = EdgeCases.NormalizePan(x.SellerPan) ?? "";
            return (EdgeCases.DuplicateKey(pan, x.BillNo, bs), EdgeCases.InstrumentOf(x.PayMethod) != PaymentInstrument.Cash);
        }).ToList();

    private static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(json); } catch (JsonException) { return null; }
    }
}

public sealed record CycleDto(string Id, string StartBs, string EndBs, DateOnly StartAd, DateOnly EndAd, DateTimeOffset RegistrationClosesAt,
    DateOnly DrawDate, bool DrawDateEstimated, DateOnly? AnnouncedOn, DateOnly ClaimDeadline, int DailyPrizeCount, int BumperPrizeCount, string Status)
{
    public static CycleDto From(DrawCycle c) => new(c.Id, c.StartBs.ToString(), c.EndBs.ToString(), c.StartAd, c.EndAd, c.RegistrationClosesAt,
        c.DrawDate, c.DrawDateSource == DateSource.Rule, c.AnnouncedOn, c.ClaimDeadline, c.DailyPrizeCount, c.BumperPrizeCount, c.Status.ToString());
}
