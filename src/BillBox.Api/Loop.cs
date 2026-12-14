using System.Globalization;
using System.Text.RegularExpressions;

namespace BillBox.Api;

/// <summary>
/// The closed loop in one place. Two ways in:
///  1. Gateway: payment completed (verified with eSewa / Test gateway) → reminders + draw entry → bill scanned.
///  2. Upload: receipt uploaded for something paid outside BillBox → draw entry (auto for wallet/QR, register for cash/card).
/// All methods run inside a JsonStore write.
/// </summary>
public static partial class Loop
{
    [GeneratedRegex(@"^\d{9}$")] public static partial Regex Pan();

    public static readonly string[] UploadMethods = ["cash", "card", "wallet", "qr", "other"];
    // Real IRD form (Dec 2026): "Manual enrollment is available only for cash payments. QR and card payments are enrolled automatically."

    /// <summary>Methods IRD enters automatically (electronic payments through a licensed PSP).</summary>
    public static bool AutoEntered(string method) => method is "wallet" or "qr" or "card" or "esewa" or "khalti";

    /// <summary>
    /// Applies a gateway verdict to a payment and records what the gateway reported. Idempotent.
    /// Returns the payment id when it is (now) completed, otherwise null.
    /// </summary>
    public static string? ApplyGatewayResult(StoreData d, string paymentId, GatewayResult g,
        DrawCalendar cal, PrizeOptions prize, ReminderOptions rem)
    {
        var p = d.Payments.First(x => x.Id == paymentId);
        p.GatewayStatus = g.Status;
        p.GatewayCheckedAt = DateTimeOffset.UtcNow;
        p.GatewayRaw = g.Raw ?? p.GatewayRaw;
        p.RefId = g.RefId ?? p.RefId;
        p.GatewayTransactionCode = g.TransactionCode ?? p.GatewayTransactionCode;

        if (p.Status == PaymentStatus.Completed) return p.Id;
        if (g.Status != "COMPLETE")
        {
            if (g.Status is not ("PENDING" or "AMBIGUOUS" or "UNKNOWN")) p.Status = PaymentStatus.Failed;
            return null;
        }
        p.Status = PaymentStatus.Completed;
        p.PaidAt = DateTimeOffset.UtcNow;
        OnPaymentCompleted(d, p, cal, prize, rem);
        return p.Id;
    }

    private static void OnPaymentCompleted(StoreData d, Payment p, DrawCalendar cal, PrizeOptions prize, ReminderOptions rem)
    {
        var seq = 1;
        foreach (var offset in rem.EffectiveOffsets)
        {
            if (!TimeSpan.TryParse(offset, CultureInfo.InvariantCulture, out var ts)) continue;
            d.Reminders.Add(new Reminder
            {
                Id = Ids.New("REM"), UserId = p.UserId, PaymentId = p.Id, Sequence = seq++, DueAt = p.PaidAt!.Value + ts
            });
        }

        var entry = NewEntry(cal, DrawCalendar.ToNepalDate(p.PaidAt!.Value), p.UserId, "gateway", p.Gateway, p.MerchantName, p.Amount, prize);
        entry.PaymentId = p.Id;
        // IRD enters electronic payments itself. The gateways' APIs return no IRD coupon number, so we keep their
        // reference as proof of payment; the user can add the coupon later if IRD shows one (POST /entries/{id}/coupon).
        // ASSUMPTION: A16 — neither eSewa ePay nor Khalti's lookup API reports the IRD prize coupon.
        entry.GatewayRef = p.RefId ?? p.GatewayTransactionCode;
        entry.GatewayName = p.Gateway;
        if (entry.Status != EntryStatus.NotEligible) entry.Status = EntryStatus.Entered;
        d.Entries.Add(entry);
        p.EntryId = entry.Id;
    }

    public static void OnReceiptSaved(StoreData d, Receipt r, Payment? p, DrawCalendar cal, PrizeOptions prize)
    {
        if (p is not null)
        {
            p.ReceiptId = r.Id;
            p.NoBill = false;
            CancelReminders(d, p.Id);
            var e = d.Entries.FirstOrDefault(x => x.Id == p.EntryId);
            if (e is not null) e.ReceiptId = r.Id;
            return;
        }

        var day = DateOnly.TryParseExact(r.BillDate, "yyyy-MM-dd", out var bd) ? bd : DrawCalendar.TodayInNepal();
        var entry = NewEntry(cal, day, r.UserId, "upload", r.PayMethod, r.MerchantName, r.Amount, prize);
        entry.ReceiptId = r.Id;
        if (entry.Status != EntryStatus.NotEligible)
            entry.Status = AutoEntered(r.PayMethod) ? EntryStatus.Entered : EntryStatus.NeedsRegistration;
        d.Entries.Add(entry);
    }

    public static void CancelReminders(StoreData d, string paymentId)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var r in d.Reminders.Where(r => r.PaymentId == paymentId && r.SentAt is null && r.CancelledAt is null))
            r.CancelledAt = now;
    }

    /// <summary>After the user corrects a bill: move its draw entry to the right period/amount/method. Keeps any coupon.</summary>
    public static void OnReceiptEdited(StoreData d, Receipt r, DrawCalendar cal, PrizeOptions prize)
    {
        var e = d.Entries.FirstOrDefault(x => x.ReceiptId == r.Id);
        if (e is null) return;
        e.MerchantName = r.MerchantName;
        if (e.Source != "upload") return;   // paid in BillBox: the gateway's amount and date stand
        e.Amount = r.Amount; e.PayMethod = r.PayMethod;
        var day = DateOnly.TryParseExact(r.BillDate, "yyyy-MM-dd", out var bd) ? bd : e.PurchaseDate;
        var period = cal.For(day);
        (e.PurchaseDate, e.PeriodStart, e.PeriodEnd, e.DrawDate, e.DrawDateApproximate) = (day, period.Start, period.End, period.DrawDate, period.Approximate);
        if (e.Status is EntryStatus.Won or EntryStatus.Claimed || e.TicketNo is not null) return;
        e.Status = r.Amount <= prize.MinimumAmount ? EntryStatus.NotEligible
            : AutoEntered(r.PayMethod) ? EntryStatus.Entered : EntryStatus.NeedsRegistration;
    }

    private static Entry NewEntry(DrawCalendar cal, DateOnly purchase, string userId, string source, string method,
        string merchant, decimal amount, PrizeOptions prize)
    {
        var period = cal.For(purchase);
        return new Entry
        {
            Id = Ids.New("ENT"),
            UserId = userId,
            Source = source,
            PayMethod = method,
            MerchantName = merchant,
            Amount = amount,
            PurchaseDate = purchase,
            PeriodStart = period.Start,
            PeriodEnd = period.End,
            DrawDate = period.DrawDate,
            DrawDateApproximate = period.Approximate,
            Status = amount > prize.MinimumAmount ? EntryStatus.Entered : EntryStatus.NotEligible,
            Checklist = prize.EffectiveChecklist.ToDictionary(i => i, _ => false),
            CreatedAt = DateTimeOffset.UtcNow,
        };
    }
}
