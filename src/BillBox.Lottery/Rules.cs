namespace BillBox.Lottery;

public enum Severity { Info, Warn, Block }

/// <summary>One rule outcome. <see cref="Code"/> is stable (docs/VALIDATION_MATRIX.md); the message is for people.</summary>
public sealed record RuleResult(string Code, string Field, Severity Severity, string Message);

public sealed record ValidationReport(IReadOnlyList<RuleResult> Results)
{
    public bool Passed => Results.All(r => r.Severity != Severity.Block);
    public IEnumerable<RuleResult> Blocks => Results.Where(r => r.Severity == Severity.Block);
    public IEnumerable<RuleResult> Warnings => Results.Where(r => r.Severity == Severity.Warn);
}

/// <summary>What the rules may look up. Everything is optional so a rule that lacks data is skipped, never guessed.</summary>
public sealed class RuleContext
{
    public required DateTimeOffset Now { get; init; }
    public IBsCalendar? Calendar { get; init; }
    public DrawCycleFactory? Cycles { get; init; }
    /// <summary>True when another bill already uses this duplicate key (excluding the bill being checked).</summary>
    public Func<string, bool>? IsDuplicate { get; init; }
    /// <summary>True when a digital (PSP) entry already exists for this seller + bill: blocks a second, manual entry.</summary>
    public Func<string, bool>? HasDigitalEnrolment { get; init; }
}

public static class RuleCodes
{
    // Bill eligibility (every channel)
    public const string AmountRequired = "E01_AMOUNT_REQUIRED", AmountMinimum = "E02_AMOUNT_NOT_ABOVE_100", AmountPrecision = "E03_AMOUNT_PRECISION",
        SellerPanFormat = "E04_SELLER_PAN_FORMAT", SellerPanPlaceholder = "E05_SELLER_PAN_PLACEHOLDER", InvoiceKind = "E06_NOT_PAN_VAT_INVOICE",
        InvoiceUnknown = "E07_INVOICE_KIND_UNKNOWN", Government = "E08_GOVERNMENT_SELLER", Category = "E09_EXCLUDED_CATEGORY",
        BusinessBuyer = "E10_B2B_PURCHASE", BuyerPanPresent = "E11_BUYER_PAN_PRESENT", Foreign = "E12_OUTSIDE_NEPAL",
        Currency = "E13_FOREIGN_CURRENCY", DateRequired = "E14_BILL_DATE_REQUIRED", DateFuture = "E15_BILL_DATE_FUTURE",
        DateMismatch = "E16_BS_AD_MISMATCH", DateOutOfCalendar = "E17_BS_DATE_INVALID", BillNumber = "E18_BILL_NUMBER",
        Duplicate = "E19_DUPLICATE_BILL", OneEntry = "E20_ONE_BILL_ONE_COUPON";
    // Channel and draw window
    public const string AutoEnrolled = "W01_DIGITAL_AUTO_ENROLLED", DigitalNoManual = "W02_DIGITAL_NOT_MANUAL", WindowClosed = "W03_CASH_WINDOW_CLOSED",
        WindowClosing = "W04_CASH_WINDOW_CLOSING", CycleUnknown = "W05_CYCLE_UNKNOWN", DoubleEnrolment = "W06_ALREADY_ENROLLED_DIGITALLY";
    // Cash registration form
    public const string PayerName = "P01_PAYER_NAME", PayerMobile = "P02_PAYER_MOBILE", PayerAddress = "P03_PAYER_ADDRESS",
        HumanCheck = "P04_HUMAN_CHECK";
    // Claim
    public const string CouponFormat = "C01_COUPON_FORMAT", NotAWinner = "C02_NOT_A_WINNER", AlreadyClaimed = "C03_ALREADY_CLAIMED",
        ClaimExpired = "C04_CLAIM_WINDOW_EXPIRED", ClaimClosing = "C05_CLAIM_WINDOW_CLOSING", PersonalPanRequired = "C06_PERSONAL_PAN_REQUIRED",
        PersonalPanBusiness = "C07_PERSONAL_PAN_IS_BUSINESS", PanIsSeller = "C08_PAN_EQUALS_SELLER", Bank = "C09_BANK_DETAILS",
        Image = "C10_BILL_IMAGE", MismatchPan = "C11_SELLER_PAN_MISMATCH", MismatchAmount = "C12_AMOUNT_MISMATCH",
        Documents = "C13_IRO_DOCUMENTS", OriginalBill = "C14_ORIGINAL_BILL", ClaimantPhone = "C15_CLAIMANT_PHONE",
        ClaimantName = "C16_CLAIMANT_NAME", Payout = "C17_PAYOUT";
}

/// <summary>Bill eligibility rules (Karyavidhi 2083, sections 2–3). Normalises the bill in place before checking.</summary>
public static class BillEntryRules
{
    public static ValidationReport Evaluate(BillEntry b, RuleContext ctx, bool manualRegistration = false)
    {
        var r = new List<RuleResult>();
        void Add(string code, string field, Severity s, string msg) => r.Add(new RuleResult(code, field, s, msg));

        // ---- Amount
        if (b.TotalAmount is not { } amount) Add(RuleCodes.AmountRequired, "totalAmount", Severity.Block, "The bill total is missing.");
        else
        {
            if (amount != Math.Round(amount, 2)) { b.TotalAmount = Math.Round(amount, 2, MidpointRounding.AwayFromZero); Add(RuleCodes.AmountPrecision, "totalAmount", Severity.Info, "Rounded the total to paisa."); }
            if (b.TotalAmount <= LotteryConstants.MinimumAmountExclusive)
                Add(RuleCodes.AmountMinimum, "totalAmount", Severity.Block, $"The bill must be more than Rs {LotteryConstants.MinimumAmountExclusive:0}. Rs 100.00 exactly doesn't qualify.");
        }

        // ---- Seller
        var pan = EdgeCases.NormalizePan(b.SellerPan);
        if (pan is null) Add(RuleCodes.SellerPanFormat, "sellerPan", Severity.Block, "The seller PAN must be 9 digits. Bills from sellers without a PAN don't count.");
        else
        {
            b.SellerPan = pan;
            if (EdgeCases.IsPlaceholderPan(pan)) Add(RuleCodes.SellerPanPlaceholder, "sellerPan", Severity.Block, "This PAN isn't a real registration number.");
        }
        // A handwritten shop bill is often read as a "cash memo", but with the seller's PAN printed on it it is a PAN bill,
        // and IRD accepts it. A cash memo without a PAN already fails E04. Only an estimate is never a sale.
        if (b.InvoiceKind == InvoiceKind.CashMemo && pan is not null && !EdgeCases.IsPlaceholderPan(pan)) b.InvoiceKind = InvoiceKind.PanInvoice;
        switch (b.InvoiceKind)
        {
            case InvoiceKind.Estimate:
                Add(RuleCodes.InvoiceKind, "invoiceKind", Severity.Block, "An estimate isn't a sale. Only the PAN or VAT bill you get when you pay counts."); break;
            case InvoiceKind.Unknown:
                Add(RuleCodes.InvoiceUnknown, "invoiceKind", Severity.Warn, "Check that this is a PAN or VAT invoice (it shows the seller's PAN)."); break;
        }
        var category = b.SellerCategory != SellerCategory.General ? b.SellerCategory : EdgeCases.DetectCategory(b.SellerName);
        if (category == SellerCategory.Government)
            Add(RuleCodes.Government, "sellerCategory", Severity.Block, "Invoices from government bodies and public institutions don't count.");
        else if (category != SellerCategory.General)
            Add(RuleCodes.Category, "sellerCategory", Severity.Block, category switch
            {
                SellerCategory.Telecom => "Telecom bills don't count.",
                SellerCategory.Internet => "Internet bills don't count.",
                SellerCategory.Electricity => "Electricity bills don't count.",
                SellerCategory.Vehicle => "Vehicles and transport equipment don't count.",
                _ => "Airline tickets don't count.",
            });

        // ---- Buyer (personal consumption only)
        var buyerPan = EdgeCases.NormalizePan(b.BuyerPan);
        if (b.BuyerIsBusiness == true) Add(RuleCodes.BusinessBuyer, "buyerPan", Severity.Block, "Business (B2B) purchases don't count. Only personal purchases do.");
        else if (buyerPan is not null && b.BuyerIsBusiness is null)
            Add(RuleCodes.BuyerPanPresent, "buyerPan", Severity.Warn, "The bill shows a buyer PAN. If this was bought for a business it doesn't count.");

        // ---- Geography
        if (!string.Equals(b.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            Add(RuleCodes.Foreign, "countryCode", Severity.Block, "Only purchases made inside Nepal count.");
        if (!string.Equals(b.CurrencyCode, "NPR", StringComparison.OrdinalIgnoreCase))
            Add(RuleCodes.Currency, "currencyCode", Severity.Block, "The bill must be in Nepali rupees.");

        // ---- Dates
        var today = EdgeCases.NepalDate(ctx.Now);
        if (b.BillDateBs is { } bs && ctx.Calendar is { } cal)
        {
            var bsAd = cal.ToAd(bs);
            if (bsAd is null) Add(RuleCodes.DateOutOfCalendar, "billDateBs", Severity.Block, $"{bs} isn't a real Nepali date (that month is shorter).");
            else if (b.BillDateAd is { } ad && ad != bsAd) Add(RuleCodes.DateMismatch, "billDateBs", Severity.Block, $"The Nepali date {bs} is {bsAd:yyyy-MM-dd}, not {ad:yyyy-MM-dd}. Fix one of them.");
            else b.BillDateAd ??= bsAd;
        }
        if (b.BillDateAd is { } d && ctx.Calendar is { } c2 && b.BillDateBs is null) b.BillDateBs = c2.ToBs(d);
        if (b.BillDateAd is null) Add(RuleCodes.DateRequired, "billDate", Severity.Block, "The bill date is missing.");
        else if (b.BillDateAd > today) Add(RuleCodes.DateFuture, "billDate", Severity.Block, "The bill date is in the future.");

        // ---- Bill number + duplicates
        b.BillNumber = EdgeCases.NormalizeBillNumber(b.BillNumber);
        if (b.BillNumber.Length is 0 or > 50) Add(RuleCodes.BillNumber, "billNumber", Severity.Block, "Enter the bill number as printed (up to 50 characters).");
        if (pan is not null && b.BillNumber.Length > 0)
        {
            b.DuplicateKey = EdgeCases.DuplicateKey(pan, b.BillNumber, b.BillDateBs);
            if (ctx.IsDuplicate?.Invoke(b.DuplicateKey) == true)
                Add(RuleCodes.Duplicate, "billNumber", Severity.Block, "This bill (same seller, number and fiscal year) is already entered. One bill gets one coupon.");
        }

        // ---- Channel and draw window
        b.Channel = EdgeCases.ChannelOf(b.Instrument);
        if (b.Channel == EntryChannel.Digital)
        {
            Add(RuleCodes.AutoEnrolled, "channel", Severity.Info, "Paid digitally: the payment provider enters it automatically and the coupon appears in your wallet or bank app.");
            if (manualRegistration) Add(RuleCodes.DigitalNoManual, "channel", Severity.Block, "Only cash bills are registered on prize.ird.gov.np. Digital payments are already entered.");
        }
        else if (b.BillDateAd is { } billDay)
        {
            if (b.DuplicateKey.Length > 0 && ctx.HasDigitalEnrolment?.Invoke(b.DuplicateKey) == true)
                Add(RuleCodes.DoubleEnrolment, "channel", Severity.Block, "This bill was already entered through a digital payment.");
            var cycle = ctx.Cycles?.For(billDay, ctx.Now);
            if (cycle is null) Add(RuleCodes.CycleUnknown, "billDate", Severity.Warn, "Couldn't work out the draw period for this date.");
            else
            {
                b.DrawCycleId = cycle.Id;
                if (ctx.Now > cycle.RegistrationClosesAt)
                    Add(RuleCodes.WindowClosed, "billDate", Severity.Block, $"The registration window for this bill ({cycle.StartBs}–{cycle.EndBs} BS) closed on {cycle.EndAd:yyyy-MM-dd}.");
                else if (cycle.RegistrationClosesAt - ctx.Now < TimeSpan.FromDays(2))
                    Add(RuleCodes.WindowClosing, "billDate", Severity.Warn, $"Register it soon: the window closes at the end of {cycle.EndAd:yyyy-MM-dd} (Nepal time).");
            }
        }

        b.Status = r.Any(x => x.Severity == Severity.Block)
            ? r.Any(x => x.Code == RuleCodes.WindowClosed) && r.Count(x => x.Severity == Severity.Block) == 1 ? BillEntryStatus.Expired : BillEntryStatus.Ineligible
            : b.Channel == EntryChannel.Digital ? BillEntryStatus.AutoEnrolled
            : b.Status == BillEntryStatus.Registered ? BillEntryStatus.Registered : BillEntryStatus.PendingRegistration;
        return new ValidationReport(r);
    }
}

/// <summary>The cash registration form on prize.ird.gov.np: bill rules plus the payer section.</summary>
public static class CashRegistrationRules
{
    public static ValidationReport Evaluate(BillEntry b, RuleContext ctx)
    {
        var r = BillEntryRules.Evaluate(b, ctx, manualRegistration: true).Results.ToList();
        var name = b.PayerName?.Trim() ?? "";
        if (name.Length is < 2 or > 100 || name.Any(char.IsDigit))
            r.Add(new(RuleCodes.PayerName, "payerName", Severity.Block, "Enter your name (2–100 letters, no numbers)."));
        else b.PayerName = name;
        var mobile = EdgeCases.NormalizeMobile(b.PayerMobile);
        if (mobile is null) r.Add(new(RuleCodes.PayerMobile, "payerMobile", Severity.Block, "Enter a 10-digit Nepali mobile number (starts with 96, 97 or 98)."));
        else b.PayerMobile = mobile;
        var a = b.PayerAddress;
        if (a is null || string.IsNullOrWhiteSpace(a.District) && string.IsNullOrWhiteSpace(a.Location))
            r.Add(new(RuleCodes.PayerAddress, "payerAddress", Severity.Block, "Enter your address (district and place)."));
        else if (a.Province is { } p && p is < 1 or > 7)
            r.Add(new(RuleCodes.PayerAddress, "payerAddress.province", Severity.Block, "Province must be 1–7."));
        r.Add(new(RuleCodes.HumanCheck, "turnstile", Severity.Info, "IRD's human check is done by you on the portal. BillBox never solves it."));
        return new ValidationReport(r);
    }
}

/// <summary>Prize claim rules: pre-submission form and in-person verification at the Inland Revenue Office.</summary>
public static class ClaimRules
{
    public static ValidationReport Evaluate(Claim c, Coupon coupon, DrawCycle cycle, BillEntry bill, RuleContext ctx, bool forSubmission = true)
    {
        var r = new List<RuleResult>();
        void Add(string code, string field, Severity s, string msg) => r.Add(new RuleResult(code, field, s, msg));
        var today = EdgeCases.NepalDate(ctx.Now);

        // ---- Coupon state
        if (EdgeCases.NormalizeCoupon(c.CouponCode) is not { } code || code != coupon.Code)
            Add(RuleCodes.CouponFormat, "couponCode", Severity.Block, "Enter the 12-digit winning coupon exactly as published.");
        if (coupon.Status == CouponStatus.Claimed) Add(RuleCodes.AlreadyClaimed, "couponCode", Severity.Block, "This coupon has already been claimed.");
        else if (coupon.Status != CouponStatus.Won || coupon.WonTier is null) Add(RuleCodes.NotAWinner, "couponCode", Severity.Block, "This coupon isn't on the winners' list.");

        // ---- 15-day window, counted in Nepal days from the announcement (inclusive of day 15)
        c.Deadline = cycle.ClaimDeadline;
        if (cycle.AnnouncedOn is null) Add(RuleCodes.ClaimClosing, "deadline", Severity.Warn, $"Results aren't marked as announced yet; assuming the window ends {c.Deadline:yyyy-MM-dd}.");
        if (today > c.Deadline)
        {
            Add(RuleCodes.ClaimExpired, "deadline", Severity.Block, $"The 15-day claim window ended on {c.Deadline:yyyy-MM-dd}. Unclaimed prizes go to the Prime Minister's Natural Disaster Relief Fund.");
            if (coupon.Status == CouponStatus.Won) coupon.Status = CouponStatus.Forfeited;
        }
        else if (c.Deadline.DayNumber - today.DayNumber <= 3)
            Add(RuleCodes.ClaimClosing, "deadline", Severity.Warn, $"Only {c.Deadline.DayNumber - today.DayNumber + 1} day(s) left to claim (last day {c.Deadline:yyyy-MM-dd}).");

        // ---- Claimant
        if (string.IsNullOrWhiteSpace(c.ClaimantName) || c.ClaimantName.Trim().Length < 2) Add(RuleCodes.ClaimantName, "claimantName", Severity.Block, "Enter the winner's full name.");
        if (EdgeCases.NormalizeMobile(c.ClaimantPhone) is not { } phone) Add(RuleCodes.ClaimantPhone, "claimantPhone", Severity.Block, "Enter a 10-digit Nepali mobile number.");
        else c.ClaimantPhone = phone;

        var personalPan = EdgeCases.NormalizePan(c.PersonalPan);
        if (personalPan is null) Add(RuleCodes.PersonalPanRequired, "personalPan", Severity.Block, "A personal PAN is required to claim a prize (it isn't needed to enter).");
        else
        {
            c.PersonalPan = personalPan;
            if (c.PersonalPanIsBusiness == true) Add(RuleCodes.PersonalPanBusiness, "personalPan", Severity.Block, "This is a business PAN. The claim needs the winner's personal PAN.");
            if (personalPan == EdgeCases.NormalizePan(bill.SellerPan)) Add(RuleCodes.PanIsSeller, "personalPan", Severity.Block, "The personal PAN can't be the seller's PAN.");
        }

        // ---- Bank (account number checked, then reduced to its last four digits)
        var account = EdgeCases.NormalizeAccount(c.BankAccountNumber);
        if (string.IsNullOrWhiteSpace(c.BankName) || string.IsNullOrWhiteSpace(c.BankBranch) || account is null && c.BankAccountLast4 is null)
            Add(RuleCodes.Bank, "bank", Severity.Block, "Enter the bank name, branch and account number (8–20 digits).");
        if (account is not null) c.BankAccountLast4 = EdgeCases.Last4(account);
        c.BankAccountNumber = null;

        // ---- Bill image: < 5 MB, JPG/PNG/WebP by content
        if (forSubmission)
        {
            if (c.BillImageBytes is not { } size || c.BillImageHeader is null) Add(RuleCodes.Image, "billImage", Severity.Block, "Attach a photo of the bill (JPG, PNG or WebP, under 5 MB).");
            else
            {
                var sniffed = EdgeCases.SniffImageType(c.BillImageHeader);
                if (size >= LotteryConstants.MaxClaimImageBytes) Add(RuleCodes.Image, "billImage", Severity.Block, $"The bill photo is {size / 1048576.0:0.0} MB. It must be under 5 MB.");
                if (sniffed is null) Add(RuleCodes.Image, "billImage", Severity.Block, "The bill photo must be a JPG, PNG or WebP image.");
                else if (c.BillImageContentType is { } ct && !string.Equals(ct, sniffed, StringComparison.OrdinalIgnoreCase) && !(ct == "image/jpg" && sniffed == "image/jpeg"))
                    Add(RuleCodes.Image, "billImage", Severity.Warn, $"The file says {ct} but is really {sniffed}; it will be sent as {sniffed}.");
                if (sniffed is not null) c.BillImageContentType = sniffed;
            }
        }

        // ---- Claim must match the winning bill
        if (EdgeCases.NormalizePan(c.SellerPan) is { } sp && EdgeCases.NormalizePan(bill.SellerPan) is { } bp && sp != bp)
            Add(RuleCodes.MismatchPan, "sellerPan", Severity.Block, "The seller PAN doesn't match the winning bill.");
        if (bill.TotalAmount is { } total && Math.Round(c.Amount, 2) != Math.Round(total, 2))
            Add(RuleCodes.MismatchAmount, "amount", Severity.Block, $"The amount must match the winning bill (Rs {total:0.00}).");

        // ---- In-person verification at the IRO
        var missing = new List<string>();
        if (!c.HasOriginalBill) missing.Add("the original paper bill");
        if (!c.HasPanCard) missing.Add("your personal PAN card");
        if (c.IdDocument is null) missing.Add("an ID (citizenship, national ID, passport or driving licence)");
        if (missing.Count > 0) Add(RuleCodes.Documents, "documents", Severity.Warn, "Take to the Inland Revenue Office: " + string.Join(", ", missing) + ", and your bank details.");
        if (bill.Channel == EntryChannel.Digital)
            Add(RuleCodes.OriginalBill, "documents", Severity.Info, "Even for QR or wallet winners, the original paper bill is required at the IRO.");

        // ---- Payout
        if (coupon.WonTier is { } tier)
        {
            var p = PrizeTable.For(tier);
            c.Tier = tier; c.GrossAmount = p.Gross; c.TaxWithheld = p.Tax; c.NetAmount = p.Net;
            Add(RuleCodes.Payout, "payout", Severity.Info, $"{tier} prize: Rs {p.Gross:N0} gross, Rs {p.Tax:N0} withheld (25% windfall tax), Rs {p.Net:N0} paid.");
        }
        return new ValidationReport(r);
    }
}
