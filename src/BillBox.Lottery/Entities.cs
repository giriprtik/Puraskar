namespace BillBox.Lottery;

// ============================================================================================
//  Entities. Mirrors docs/db/schema.sql one-to-one (table = class, column = property), so an
//  EF Core DbContext can map them without changes. Money is decimal(12,2) NPR; dates the bill
//  carries are DateOnly (AD) plus the BS date as printed; instants are DateTimeOffset (UTC stored).
// ============================================================================================

/// <summary>How the bill reached the draw: PSP/NRB auto-enrolment (digital) or manual portal entry (cash).</summary>
public enum EntryChannel { Digital, Cash }

/// <summary>How the buyer paid. Everything except <see cref="Cash"/> is a digital channel.</summary>
public enum PaymentInstrument { Cash, Qr, MobileBanking, Wallet, Card, Other }

public enum InvoiceKind { Unknown, PanInvoice, VatInvoice, AbbreviatedTaxInvoice, CashMemo, Estimate }

/// <summary>What the seller sells, as far as the programme cares. Only <see cref="General"/> qualifies.</summary>
public enum SellerCategory { General, Telecom, Internet, Electricity, Vehicle, Airline, Government }

public enum BillEntryStatus
{
    Draft,               // read from the bill, not validated yet
    Ineligible,          // failed a blocking rule
    PendingRegistration, // cash bill, valid, waiting for the user to register it on prize.ird.gov.np
    Registered,          // cash bill registered, coupon issued by the portal
    AutoEnrolled,        // digital payment, enrolled by the PSP; coupon shows in the wallet/bank app
    Expired              // cash bill whose fortnight closed before it was registered
}

public enum CouponSource { IrdPortal, PspAuto }
public enum CouponStatus { Active, Won, Claimed, Forfeited, Lost }

public enum DrawCycleStatus { Upcoming, Open, Closed, Drawn, Announced, Settled }
public enum DateSource { Rule, Official }

public enum PrizeTier { Daily, Bumper }
public enum ClaimStatus { Draft, PreSubmitted, IroVerified, Paid, Rejected, Forfeited }
public enum IdDocumentKind { Citizenship, NationalId, Passport, DrivingLicence }

public sealed record PayerAddress(int? Province, string? District, string? Location);

public sealed class BillEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public EntryChannel Channel { get; set; }
    public PaymentInstrument Instrument { get; set; }

    // Invoice details (portal form, section "Bill Details")
    public string BillNumber { get; set; } = "";
    public string SellerPan { get; set; } = "";             // 9 digits, normalised
    public string? SellerName { get; set; }
    public InvoiceKind InvoiceKind { get; set; }
    public SellerCategory SellerCategory { get; set; }
    public DateOnly? BillDateAd { get; set; }
    public BsDate? BillDateBs { get; set; }
    public decimal? TotalAmount { get; set; }
    public string CurrencyCode { get; set; } = "NPR";
    public string CountryCode { get; set; } = "NP";          // where the purchase happened

    // Buyer side of the invoice (B2B detection)
    public string? BuyerPan { get; set; }
    public bool? BuyerIsBusiness { get; set; }               // null = unknown

    // Payer details (portal form, section "Payer Details"; cash only)
    public string? PayerName { get; set; }
    public string? PayerMobile { get; set; }                 // 10 digits, normalised
    public PayerAddress? PayerAddress { get; set; }

    public string? DrawCycleId { get; set; }
    public string DuplicateKey { get; set; } = "";           // see EdgeCases.DuplicateKey
    public BillEntryStatus Status { get; set; } = BillEntryStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RegisteredAt { get; set; }
}

public sealed class Coupon
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = "";                    // 12 digits
    public Guid BillEntryId { get; set; }
    public string DrawCycleId { get; set; } = "";
    public CouponSource Source { get; set; }
    public CouponStatus Status { get; set; } = CouponStatus.Active;
    public PrizeTier? WonTier { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
}

public sealed class DrawCycle
{
    public string Id { get; set; } = "";                      // "2083-08-H2" = Mangsir 16–end, 2083
    public int BsYear { get; set; }
    public int BsMonth { get; set; }
    public int Half { get; set; }                             // 1 = days 1–15, 2 = days 16–end
    public BsDate StartBs { get; set; }
    public BsDate EndBs { get; set; }
    public DateOnly StartAd { get; set; }
    public DateOnly EndAd { get; set; }
    /// <summary>Last instant a cash bill of this cycle can be registered: end of EndAd, Nepal time.</summary>
    public DateTimeOffset RegistrationClosesAt { get; set; }
    public DateOnly DrawDate { get; set; }
    public DateSource DrawDateSource { get; set; }
    public DateOnly? AnnouncedOn { get; set; }
    public int DailyPrizeCount { get; set; }                  // one per day of the cycle (14–17 for a second half)
    public int BumperPrizeCount { get; set; } = 1;
    public DrawCycleStatus Status { get; set; }

    public int Days => EndAd.DayNumber - StartAd.DayNumber + 1;
    /// <summary>Last day a winner can claim: 15 days after the announcement (draw date until it is announced).</summary>
    public DateOnly ClaimDeadline => (AnnouncedOn ?? DrawDate).AddDays(LotteryConstants.ClaimWindowDays);
}

public sealed class Claim
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CouponId { get; set; }
    public string UserId { get; set; } = "";
    public PrizeTier Tier { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal TaxWithheld { get; set; }
    public decimal NetAmount { get; set; }

    // Pre-submission form on prize.ird.gov.np
    public string CouponCode { get; set; } = "";
    public string SellerPan { get; set; } = "";
    public decimal Amount { get; set; }
    public string ClaimantName { get; set; } = "";
    public string? ClaimantAddress { get; set; }
    public string ClaimantPhone { get; set; } = "";
    public string? PersonalPan { get; set; }
    public bool? PersonalPanIsBusiness { get; set; }
    public string BankName { get; set; } = "";
    public string BankBranch { get; set; } = "";
    /// <summary>Only checked in memory. Stored as <see cref="BankAccountLast4"/> (minimal PII).</summary>
    public string? BankAccountNumber { get; set; }
    public string? BankAccountLast4 { get; set; }
    public long? BillImageBytes { get; set; }
    public string? BillImageContentType { get; set; }
    public byte[]? BillImageHeader { get; set; }               // first bytes, for the magic-number check

    // In-person verification at the Inland Revenue Office
    public bool HasOriginalBill { get; set; }
    public bool HasPanCard { get; set; }
    public IdDocumentKind? IdDocument { get; set; }
    public string? IroOffice { get; set; }

    public ClaimStatus Status { get; set; } = ClaimStatus.Draft;
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateOnly Deadline { get; set; }
}
