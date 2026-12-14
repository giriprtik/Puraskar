using System.Security.Claims;

namespace BillBox.Api;

public enum PaymentStatus { Initiated, Completed, Failed }

/// <summary>Where an entry stands in the IRD Taxpayer Incentive Prize draw.</summary>
public enum EntryStatus
{
    NotEligible,        // Rs 100 or less
    NeedsRegistration,  // cash/card bill: user registers it at prize.ird.gov.np and pastes the coupon no.
    Entered,            // in the draw (wallet/QR/gateway payments are entered automatically)
    Won,                // user marked it as a winner from the published list
    Claimed             // user submitted the claim at the IRD office
}

// ---------- Accounts ----------

public sealed class User
{
    public string Id { get; set; } = "";
    public string Phone { get; set; } = "";          // normalised 10-digit Nepali mobile, e.g. 9841234567
    public string? Name { get; set; }
    public string? Address { get; set; }             // IRD's enrolment and claim forms ask for it
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public sealed class Session
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string TokenHash { get; set; } = "";      // SHA-256 of the bearer token; the token itself is never stored
    public string? Device { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class OtpChallenge
{
    public string Id { get; set; } = "";
    public string Phone { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

// ---------- The loop ----------

public sealed class Merchant
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Pan { get; set; } = "";
    public string Area { get; set; } = "";
    /// <summary>The shop's own eSewa ePay merchant code and secret. Empty → the default (sandbox) merchant.</summary>
    public string? EsewaProductCode { get; set; }
    public string? EsewaSecretKey { get; set; }
}

public sealed class Payment
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string MerchantId { get; set; } = "";
    public string MerchantName { get; set; } = "";
    public string SellerPan { get; set; } = "";
    public decimal Amount { get; set; }
    public string TransactionUuid { get; set; } = "";
    public PaymentStatus Status { get; set; } = PaymentStatus.Initiated;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }

    // What the payment gateway told us (eSewa status API, or the Test gateway)
    public string Gateway { get; set; } = "esewa";   // "esewa" | "khalti"
    public string? GatewaySessionId { get; set; }    // Khalti pidx
    public string? EsewaProductCode { get; set; }     // merchant the money went to (the shop's own)
    public string? GatewayStatus { get; set; }        // COMPLETE, PENDING, CANCELED, ... as reported
    public string? RefId { get; set; }                // gateway reference id
    public string? GatewayTransactionCode { get; set; }
    public DateTimeOffset? GatewayCheckedAt { get; set; }
    public string? GatewayRaw { get; set; }           // raw status response, for support and audits
    public string? ReturnUrl { get; set; }            // where the browser returns after the gateway (bundled app origin)

    public bool NoBill { get; set; }
    public string? ReceiptId { get; set; }
    public string? EntryId { get; set; }

    public bool AwaitingBill => Status == PaymentStatus.Completed && ReceiptId is null && !NoBill;
}

public sealed class Receipt
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? PaymentId { get; set; }
    public string PayMethod { get; set; } = "esewa";  // esewa (gateway) | cash | card | wallet | qr | other
    public string MerchantName { get; set; } = "";
    public string BillNo { get; set; } = "";
    public string SellerPan { get; set; } = "";
    public decimal Amount { get; set; }
    public string BillDate { get; set; } = "";       // AD, yyyy-MM-dd (drives the draw period)
    public string? BillDateBs { get; set; }           // as printed on the bill, e.g. 2083/08/20 (Nepali calendar)
    public string ImageFile { get; set; } = "";
    public string ContentType { get; set; } = "image/jpeg";
    public string Sha256 { get; set; } = "";
    public bool KeptOriginal { get; set; }
    /// <summary>Every field read from the bill (shop, items, totals, other fields…), as the user confirmed it. JSON.</summary>
    public string? Details { get; set; }
    /// <summary>Seller PAN + bill no. + date, as computed by the receipt reader; used to catch the same bill twice.</summary>
    public string? Fingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Entry
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Source { get; set; } = "gateway";  // "gateway" (paid in BillBox) | "upload" (receipt uploaded)
    public string PayMethod { get; set; } = "esewa";
    public string? PaymentId { get; set; }
    public string? ReceiptId { get; set; }
    public string MerchantName { get; set; } = "";
    public decimal Amount { get; set; }
    public string? TicketNo { get; set; }
    public string? TicketSource { get; set; }         // "ird-autofill" | "manual" (the IRD prize coupon)
    /// <summary>Payment reference from eSewa/Khalti (proof of the electronic payment IRD enters automatically). Not an IRD coupon.</summary>
    public string? GatewayRef { get; set; }
    public string? GatewayName { get; set; }
    public EntryStatus Status { get; set; }
    public DateOnly PurchaseDate { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public DateOnly DrawDate { get; set; }
    public bool DrawDateApproximate { get; set; }
    public DateOnly? AnnouncedOn { get; set; }
    /// <summary>"Daily" or "Bumper", as published on the winners' list.</summary>
    public string? PrizeTier { get; set; }
    public DateOnly? ClaimDeadline { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public Dictionary<string, bool> Checklist { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Reminder
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string PaymentId { get; set; } = "";
    public int Sequence { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
}

public sealed class StoreData
{
    public List<User> Users { get; set; } = new();
    public List<Session> Sessions { get; set; } = new();
    public List<OtpChallenge> Otps { get; set; } = new();
    public List<Payment> Payments { get; set; } = new();
    public List<Receipt> Receipts { get; set; } = new();
    public List<Entry> Entries { get; set; } = new();
    public List<Reminder> Reminders { get; set; } = new();
}

// ---------- Options ----------

public sealed class ReminderOptions
{
    /// <summary>Offsets after payment completion, e.g. "00:00:02", "00:30:00", "1.00:00:00".</summary>
    /// Empty → <see cref="DefaultOffsets"/>. (Config binding appends to pre-filled arrays, so defaults live apart.)
    public string[] Offsets { get; set; } = [];
    public static readonly string[] DefaultOffsets = ["00:00:02", "00:30:00", "03:00:00", "1.00:00:00"];
    public IEnumerable<string> EffectiveOffsets => Offsets.Length > 0 ? Offsets : DefaultOffsets;
    public int SnoozeMinutes { get; set; } = 30;
}

public sealed class PrizeOptions
{
    public decimal MinimumAmount { get; set; } = 100;    // purchase must be MORE than this
    public int ClaimWindowDays { get; set; } = 15;
    public string[] ClaimChecklist { get; set; } = [];
    public static readonly string[] DefaultChecklist =
        ["Original bill", "Citizenship / NID / passport / licence copy", "PAN", "Bank account details"];
    public IEnumerable<string> EffectiveChecklist => (ClaimChecklist.Length > 0 ? ClaimChecklist : DefaultChecklist).Distinct();
    public List<Merchant> Merchants { get; set; } = new();
}

public sealed class AuthOptions
{
    public int CodeTtlSeconds { get; set; } = 300;
    public int ResendCooldownSeconds { get; set; } = 30;
    public int MaxAttempts { get; set; } = 5;
    public int SessionDays { get; set; } = 90;
    /// <summary>Development only: return the OTP in the API response so testing needs no SMS gateway.</summary>
    public bool ShowCodeInResponse { get; set; }
}

// ---------- Requests ----------

public sealed record CreatePaymentRequest(string? MerchantId, decimal Amount, string? ReturnUrl, string? Gateway = "esewa");
public sealed record CouponRequest(string? CouponNo, string? Source);
public sealed record ReceiptUpdateRequest(string? BillNo, string? SellerPan, decimal? Amount, string? BillDate, string? BillDateBs, string? MerchantName, string? PayMethod, System.Text.Json.JsonElement? Details = null);
public sealed record WonRequest(DateOnly? AnnouncedOn, string? Tier = null);
public sealed record ChecklistRequest(string? Item, bool Done);
public sealed record OtpRequest(string? Phone);
public sealed record VerifyRequest(string? Phone, string? Code, string? Device);
public sealed record ProfileRequest(string? Name, string? Address);

public static class Ids
{
    public static string New(string prefix) =>
        $"{prefix}-{DateTime.UtcNow:yyMMddHHmmss}-{Convert.ToHexString(Guid.NewGuid().ToByteArray())[..6]}";
}

public static class UserExtensions
{
    public static string UserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Not signed in.");
}
