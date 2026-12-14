namespace BillBox.Lottery;

/// <summary>Programme constants (Karyavidhi 2083). Change here, not in the rules.</summary>
public static class LotteryConstants
{
    /// <summary>A bill must be MORE than this. NPR 100.00 exactly does not qualify.</summary>
    public const decimal MinimumAmountExclusive = 100m;
    public const int ClaimWindowDays = 15;
    public const decimal WindfallTaxRate = 0.25m;             // Section 88A, Income Tax Act 2058
    public const int CouponLength = 12;
    public const int PanLength = 9;
    public const long MaxClaimImageBytes = 5L * 1024 * 1024;  // "< 5 MB"
    public static readonly string[] ClaimImageTypes = ["image/jpeg", "image/png", "image/webp"];
    public static readonly TimeSpan NepalOffset = new(5, 45, 0);
    public const int FirstDayOfSecondHalf = 16;
}

public sealed record Payout(PrizeTier Tier, decimal Gross, decimal Tax, decimal Net);

/// <summary>Prize table. Net amounts are what IRD advertises; gross and tax follow from the 25% rate.</summary>
public static class PrizeTable
{
    public static readonly Payout Daily = Of(PrizeTier.Daily, 133_334m);
    public static readonly Payout Bumper = Of(PrizeTier.Bumper, 1_000_000m);

    public static Payout For(PrizeTier tier) => tier == PrizeTier.Daily ? Daily : Bumper;

    /// <summary>TDS rounded up to the rupee (133,334 × 25% = 33,333.50 → 33,334, net 1,00,000).</summary>
    public static Payout Of(PrizeTier tier, decimal gross)
    {
        var tax = Math.Ceiling(gross * LotteryConstants.WindfallTaxRate);
        return new Payout(tier, gross, tax, gross - tax);
    }
}
