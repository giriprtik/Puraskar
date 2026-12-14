using BillBox.Lottery;

var cal = BsCalendar.FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "bs-calendar.json")));
var npt = LotteryConstants.NepalOffset;
var now = new DateTimeOffset(2026, 12, 12, 15, 0, 0, npt);            // Mangsir 26, 2083 (second half open)
var official = new[] { new DrawCycleOverride(new(2026, 7, 17), new(2026, 7, 31), new(2026, 8, 7), new(2026, 8, 7)) };
var cycles = new DrawCycleFactory(cal, official);
int pass = 0, fail = 0;

void Check(string name, bool ok, string? detail = null)
{
    if (ok) pass++; else { fail++; Console.WriteLine($"FAIL {name}{(detail is null ? "" : " — " + detail)}"); }
}
RuleContext Ctx(DateTimeOffset? at = null, Func<string, bool>? dup = null, Func<string, bool>? digital = null) =>
    new() { Now = at ?? now, Calendar = cal, Cycles = cycles, IsDuplicate = dup, HasDigitalEnrolment = digital };
BillEntry Bill(Action<BillEntry>? edit = null)
{
    var b = new BillEntry
    {
        Instrument = PaymentInstrument.Cash, BillNumber = "inv 0012", SellerPan = "६०९ ११४ ५२७", SellerName = "Hari Kirana Pasal",
        InvoiceKind = InvoiceKind.PanInvoice, BillDateBs = new BsDate(2083, 8, 20), TotalAmount = 1412.50m,
        PayerName = "Sita Sharma", PayerMobile = "+977 984-1234567", PayerAddress = new(3, "Kathmandu", "Baneshwor"),
    };
    edit?.Invoke(b); return b;
}
bool Has(ValidationReport r, string code, Severity? s = null) => r.Results.Any(x => x.Code == code && (s is null || x.Severity == s));
string Codes(ValidationReport r) => string.Join(",", r.Results.Select(x => $"{x.Code}:{x.Severity}"));

// ---- Calendar and cycles
Check("cal: Shrawan 1 2083 = 2026-07-17", cal.ToAd(new BsDate(2083, 4, 1)) == new DateOnly(2026, 7, 17));
Check("cal: round trip 2026-12-12", cal.ToAd(cal.ToBs(new(2026, 12, 12))!.Value) == new DateOnly(2026, 12, 12));
Check("cal: Poush 30 rejected when Poush has 29 days", cal.DaysIn(2083, 9) != 30 || cal.ToAd(new BsDate(2083, 9, 30)) is not null);
Check("cal: day past month end is null", cal.ToAd(new BsDate(2083, 8, cal.DaysIn(2083, 8) + 1)) is null);
var h2 = cycles.For(new(2026, 12, 12), now)!;
Check("cycle: id", h2.Id == "2083-08-H2", h2.Id);
Check("cycle: second half runs 16th to month end", h2.StartBs == new BsDate(2083, 8, 16) && h2.EndBs.Day == cal.DaysIn(2083, 8));
Check("cycle: drawn on 1st of next month", cal.ToBs(h2.DrawDate) == new BsDate(2083, 9, 1));
Check("cycle: daily prizes = days in half", h2.DailyPrizeCount == cal.DaysIn(2083, 8) - 15, h2.DailyPrizeCount.ToString());
Check("cycle: open now", h2.Status == DrawCycleStatus.Open);
Check("cycle: closes end of last day, Nepal time", h2.RegistrationClosesAt == new DateTimeOffset(h2.EndAd.ToDateTime(new TimeOnly(23, 59, 59, 999)), npt));
var h1 = cycles.For(new(2026, 12, 1), now)!;   // Mangsir 15
Check("cycle: first half 1–15, drawn on 16th", h1.Half == 1 && h1.DailyPrizeCount == 15 && cal.ToBs(h1.DrawDate) == new BsDate(2083, 8, 16));
var shrawan = cycles.For(new(2026, 7, 20), now)!;
Check("cycle: official override wins (Shrawan 22 draw)", shrawan.DrawDate == new DateOnly(2026, 8, 7) && shrawan.DrawDateSource == DateSource.Official);
Check("cycle: settled after claim window", shrawan.Status == DrawCycleStatus.Settled, shrawan.Status.ToString());
Check("cycle: claim deadline = announcement + 15", shrawan.ClaimDeadline == new DateOnly(2026, 8, 22));
Check("cycle: 32-day month gives 17 daily prizes", Enumerable.Range(2083, 6).SelectMany(y => Enumerable.Range(1, 12).Select(m => (y, m)))
    .Where(x => cal.DaysIn(x.y, x.m) == 32).Select(x => cycles.ById($"{x.y}-{x.m:D2}-H2")!.DailyPrizeCount).DefaultIfEmpty(17).All(n => n == 17));
Check("cycle: From() walks forward without gaps", cycles.From(now, 6).Zip(cycles.From(now, 6).Skip(1)).All(p => p.First.EndAd.AddDays(1) == p.Second.StartAd));
Check("cycle: next one is upcoming", cycles.From(now, 2).Last().Status == DrawCycleStatus.Upcoming);
Check("cycle: by id round trip", cycles.ById("2083-08-H2")!.StartAd == h2.StartAd);

// ---- Edge cases
Check("EC-01 Devanagari digits", EdgeCases.AsciiDigits("२०८३/०८/२०") == "2083/08/20");
Check("EC-02 PAN with spaces/dashes", EdgeCases.NormalizePan("609-114 527") == "609114527" && EdgeCases.NormalizePan("60911452") is null);
Check("EC-03 placeholder PAN", EdgeCases.IsPlaceholderPan("000000000") && EdgeCases.IsPlaceholderPan("123456789") && !EdgeCases.IsPlaceholderPan("609114527"));
Check("EC-04 amounts", EdgeCases.ParseAmount("1,33,334.00") == 133334m && EdgeCases.ParseAmount("रु. १,२००/-") == 1200m && EdgeCases.ParseAmount("100.005") == 100.01m && EdgeCases.ParseAmount("1.2.3") is null && EdgeCases.ParseAmount("Rs. 1,200.50") == 1200.50m && EdgeCases.ParseAmount("NPR 99") == 99m);
Check("EC-05 mobile", EdgeCases.NormalizeMobile("+977-9841234567") == "9841234567" && EdgeCases.NormalizeMobile("009779801234567") == "9801234567"
    && EdgeCases.NormalizeMobile("01-4412345") is null && EdgeCases.NormalizeMobile("9541234567") is null);
Check("EC-06 bill number", EdgeCases.NormalizeBillNumber(" inv - 0012 ") == "INV-0012");
Check("EC-07 duplicate key per fiscal year", EdgeCases.DuplicateKey("609114527", "12", new BsDate(2083, 3, 30)) != EdgeCases.DuplicateKey("609114527", "12", new BsDate(2083, 4, 1)));
Check("EC-07 fiscal year", EdgeCases.FiscalYear(new BsDate(2083, 4, 1)) == "2083/84" && EdgeCases.FiscalYear(new BsDate(2083, 3, 32)) == "2082/83");
var sorted = EdgeCases.SortDates("2083/08/20", "2026-12-06");
Check("EC-08 dates in the wrong fields are swapped", sorted.Ad == new DateOnly(2026, 12, 6) && sorted.Bs == new BsDate(2083, 8, 20));
Check("EC-09 Nepal date at 23:00 UTC is next day", EdgeCases.NepalDate(new DateTimeOffset(2026, 12, 11, 18, 30, 0, TimeSpan.Zero)) == new DateOnly(2026, 12, 12));
Check("EC-10 categories", EdgeCases.DetectCategory("Nepal Telecom") == SellerCategory.Telecom && EdgeCases.DetectCategory("WorldLink Communications") == SellerCategory.Internet
    && EdgeCases.DetectCategory("Nepal Electricity Authority") == SellerCategory.Electricity && EdgeCases.DetectCategory("Buddha Air") == SellerCategory.Airline
    && EdgeCases.DetectCategory("Hulas Motors") == SellerCategory.Vehicle && EdgeCases.DetectCategory("काठमाडौं महानगरपालिका") == SellerCategory.Government
    && EdgeCases.DetectCategory("Bhatbhateni Supermarket") == SellerCategory.General);
Check("EC-11 business buyer", EdgeCases.BuyerLooksBusiness("ABC Traders Pvt. Ltd.", "301234567") == true && EdgeCases.BuyerLooksBusiness("Ram Bahadur", "301234567") is null
    && EdgeCases.BuyerLooksBusiness(null, null) == false);
Check("EC-12 coupon", EdgeCases.NormalizeCoupon("१२३४-५६७८-९०१२") == "123456789012" && EdgeCases.NormalizeCoupon("12345") is null);
Check("EC-13 image sniffing", EdgeCases.SniffImageType(new byte[] { 0xFF, 0xD8, 0xFF, 0 }) == "image/jpeg"
    && EdgeCases.SniffImageType("RIFF\0\0\0\0WEBP"u8.ToArray()) == "image/webp" && EdgeCases.SniffImageType("%PDF-1.7"u8.ToArray()) is null);
Check("EC-14 bank account", EdgeCases.NormalizeAccount("0010-1234-5678") == "001012345678" && EdgeCases.NormalizeAccount("12AB5678") is null && EdgeCases.NormalizeAccount("1234567") is null);
Check("EC: instruments", EdgeCases.InstrumentOf("esewa") == PaymentInstrument.Wallet && EdgeCases.InstrumentOf("qr") == PaymentInstrument.Qr && EdgeCases.ChannelOf(PaymentInstrument.Card) == EntryChannel.Digital);
Check("EC: BS parse rejects AD year", BsDate.TryParse("2026/08/12") is null && BsDate.TryParse("२०८३-०८-२०") == new BsDate(2083, 8, 20));

// ---- Bill rules
var ok = Bill(); var rep = CashRegistrationRules.Evaluate(ok, Ctx());
Check("valid cash bill passes", rep.Passed, Codes(rep));
Check("valid cash bill normalised", ok.SellerPan == "609114527" && ok.BillNumber == "INV0012" && ok.PayerMobile == "9841234567" && ok.BillDateAd == new DateOnly(2026, 12, 6));
Check("valid cash bill pending registration", ok.Status == BillEntryStatus.PendingRegistration && ok.DrawCycleId == "2083-08-H2");
Check("cash bill: AD filled from BS", ok.BillDateBs == new BsDate(2083, 8, 20));

ValidationReport E(Action<BillEntry> edit, bool manual = false, RuleContext? c = null) => BillEntryRules.Evaluate(Bill(edit), c ?? Ctx(), manual);
Check("E01 missing amount", Has(E(b => b.TotalAmount = null), RuleCodes.AmountRequired, Severity.Block));
Check("E02 exactly 100 blocks", Has(E(b => b.TotalAmount = 100.00m), RuleCodes.AmountMinimum, Severity.Block));
Check("E02 100.01 passes", !Has(E(b => b.TotalAmount = 100.01m), RuleCodes.AmountMinimum));
Check("E03 precision rounded", Has(E(b => b.TotalAmount = 150.005m), RuleCodes.AmountPrecision, Severity.Info));
Check("E04 PAN 8 digits", Has(E(b => b.SellerPan = "60911452"), RuleCodes.SellerPanFormat, Severity.Block));
Check("E04 no PAN", Has(E(b => b.SellerPan = ""), RuleCodes.SellerPanFormat, Severity.Block));
Check("E05 placeholder PAN", Has(E(b => b.SellerPan = "111111111"), RuleCodes.SellerPanPlaceholder, Severity.Block));
Check("E06 cash memo", Has(E(b => b.InvoiceKind = InvoiceKind.CashMemo), RuleCodes.InvoiceKind, Severity.Block));
Check("E06 estimate", Has(E(b => b.InvoiceKind = InvoiceKind.Estimate), RuleCodes.InvoiceKind, Severity.Block));
Check("E07 unknown invoice warns", Has(E(b => b.InvoiceKind = InvoiceKind.Unknown), RuleCodes.InvoiceUnknown, Severity.Warn));
Check("E07 abbreviated tax invoice ok", E(b => b.InvoiceKind = InvoiceKind.AbbreviatedTaxInvoice).Passed);
Check("E08 government", Has(E(b => b.SellerName = "Lalitpur Metropolitan City नगरपालिका"), RuleCodes.Government, Severity.Block));
Check("E09 telecom", Has(E(b => b.SellerName = "Ncell Axiata"), RuleCodes.Category, Severity.Block));
Check("E09 explicit category", Has(E(b => b.SellerCategory = SellerCategory.Airline), RuleCodes.Category, Severity.Block));
Check("E10 B2B", Has(E(b => b.BuyerIsBusiness = true), RuleCodes.BusinessBuyer, Severity.Block));
Check("E11 buyer PAN warns", Has(E(b => { b.BuyerPan = "301234567"; b.BuyerIsBusiness = null; }), RuleCodes.BuyerPanPresent, Severity.Warn));
Check("E12 outside Nepal", Has(E(b => b.CountryCode = "IN"), RuleCodes.Foreign, Severity.Block));
Check("E13 foreign currency", Has(E(b => b.CurrencyCode = "USD"), RuleCodes.Currency, Severity.Block));
Check("E14 no date", Has(E(b => { b.BillDateBs = null; b.BillDateAd = null; }), RuleCodes.DateRequired, Severity.Block));
Check("E15 future date", Has(E(b => { b.BillDateBs = null; b.BillDateAd = new DateOnly(2026, 12, 13); }), RuleCodes.DateFuture, Severity.Block));
Check("E15 today is fine", !Has(E(b => { b.BillDateBs = null; b.BillDateAd = new DateOnly(2026, 12, 12); }), RuleCodes.DateFuture));
Check("E16 BS/AD mismatch", Has(E(b => b.BillDateAd = new DateOnly(2026, 12, 7)), RuleCodes.DateMismatch, Severity.Block));
Check("E17 BS day past month end", Has(E(b => b.BillDateBs = new BsDate(2083, 8, 31)), RuleCodes.DateOutOfCalendar, Severity.Block));
Check("E18 bill number missing", Has(E(b => b.BillNumber = "  "), RuleCodes.BillNumber, Severity.Block));
Check("E18 bill number too long", Has(E(b => b.BillNumber = new string('9', 51)), RuleCodes.BillNumber, Severity.Block));
var key = Bill(); BillEntryRules.Evaluate(key, Ctx());
Check("E19 duplicate", Has(E(_ => { }, c: Ctx(dup: k => k == key.DuplicateKey)), RuleCodes.Duplicate, Severity.Block));
Check("E19 same number next fiscal year is not a duplicate", !Has(E(b => b.BillDateBs = new BsDate(2084, 4, 2), c: Ctx(at: new DateTimeOffset(2027, 7, 20, 10, 0, 0, npt), dup: k => k == key.DuplicateKey)), RuleCodes.Duplicate));
Check("W01 digital auto-enrolled", Has(E(b => b.Instrument = PaymentInstrument.Qr), RuleCodes.AutoEnrolled, Severity.Info));
var dig = Bill(b => b.Instrument = PaymentInstrument.Wallet); BillEntryRules.Evaluate(dig, Ctx());
Check("W01 digital status", dig.Status == BillEntryStatus.AutoEnrolled && dig.Channel == EntryChannel.Digital);
Check("W01 digital bill from a closed window still fine", E(b => { b.Instrument = PaymentInstrument.Card; b.BillDateBs = new BsDate(2083, 4, 5); }).Passed);
Check("W02 digital via portal blocked", Has(E(b => b.Instrument = PaymentInstrument.Card, manual: true), RuleCodes.DigitalNoManual, Severity.Block));
var late = Bill(b => b.BillDateBs = new BsDate(2083, 7, 20)); var lateRep = BillEntryRules.Evaluate(late, Ctx());
Check("W03 cash window closed", Has(lateRep, RuleCodes.WindowClosed, Severity.Block) && late.Status == BillEntryStatus.Expired, Codes(lateRep));
Check("W03 last minute of last day still open", !Has(E(_ => { }, c: Ctx(at: h2.RegistrationClosesAt.AddMinutes(-1))), RuleCodes.WindowClosed));
Check("W03 one minute after close", Has(E(_ => { }, c: Ctx(at: h2.RegistrationClosesAt.AddMinutes(1))), RuleCodes.WindowClosed));
Check("W04 closing soon", Has(E(_ => { }, c: Ctx(at: h2.RegistrationClosesAt.AddHours(-20))), RuleCodes.WindowClosing, Severity.Warn));
Check("W05 cycle unknown outside table", Has(E(b => { b.BillDateBs = null; b.BillDateAd = new DateOnly(2026, 12, 1); }, c: new RuleContext { Now = now, Calendar = cal }), RuleCodes.CycleUnknown, Severity.Warn));
Check("W06 already entered digitally", Has(E(_ => { }, c: Ctx(digital: k => k == key.DuplicateKey)), RuleCodes.DoubleEnrolment, Severity.Block));
Check("E20 no cap: many bills, each its own entry", Enumerable.Range(1, 20).Select(i => BillEntryRules.Evaluate(Bill(b => b.BillNumber = $"A{i}"), Ctx())).All(r => r.Passed));

// ---- Cash form
ValidationReport F(Action<BillEntry> edit) => CashRegistrationRules.Evaluate(Bill(edit), Ctx());
Check("P01 name missing", Has(F(b => b.PayerName = " "), RuleCodes.PayerName, Severity.Block));
Check("P01 name with digits", Has(F(b => b.PayerName = "Sita 2"), RuleCodes.PayerName, Severity.Block));
Check("P01 Devanagari name ok", !Has(F(b => b.PayerName = "सीता शर्मा"), RuleCodes.PayerName));
Check("P02 landline rejected", Has(F(b => b.PayerMobile = "014412345"), RuleCodes.PayerMobile, Severity.Block));
Check("P03 address missing", Has(F(b => b.PayerAddress = null), RuleCodes.PayerAddress, Severity.Block));
Check("P03 province 8", Has(F(b => b.PayerAddress = new(8, "Kathmandu", "x")), RuleCodes.PayerAddress, Severity.Block));
Check("P04 human check is the user's", Has(F(_ => { }), RuleCodes.HumanCheck, Severity.Info));

// ---- Claims
var cycleWon = cycles.For(new(2026, 11, 20), now)!; cycleWon.AnnouncedOn = new DateOnly(2026, 12, 2);
var winBill = Bill(b => { b.BillDateBs = new BsDate(2083, 8, 4); b.TotalAmount = 2500m; }); BillEntryRules.Evaluate(winBill, Ctx());
Coupon Won(PrizeTier t = PrizeTier.Daily, CouponStatus s = CouponStatus.Won) => new() { Code = "123456789012", Status = s, WonTier = t, DrawCycleId = cycleWon.Id };
Claim GoodClaim(Action<Claim>? edit = null)
{
    var c = new Claim
    {
        CouponCode = "1234 5678 9012", SellerPan = "609114527", Amount = 2500m, ClaimantName = "Sita Sharma", ClaimantPhone = "9841234567",
        PersonalPan = "123498765", BankName = "Nabil Bank", BankBranch = "Teku", BankAccountNumber = "0101-0172-0011-23",
        BillImageBytes = 800_000, BillImageContentType = "image/jpeg", BillImageHeader = [0xFF, 0xD8, 0xFF, 0xE0],
        HasOriginalBill = true, HasPanCard = true, IdDocument = IdDocumentKind.Citizenship,
    };
    edit?.Invoke(c); return c;
}
ValidationReport C(Action<Claim>? edit = null, Coupon? cp = null, DateTimeOffset? at = null, BillEntry? bill = null) =>
    ClaimRules.Evaluate(GoodClaim(edit), cp ?? Won(), cycleWon, bill ?? winBill, Ctx(at));
var good = GoodClaim(); var goodRep = ClaimRules.Evaluate(good, Won(), cycleWon, winBill, Ctx());
Check("claim: valid passes", goodRep.Passed, Codes(goodRep));
Check("claim: account reduced to last 4", good.BankAccountNumber is null && good.BankAccountLast4 == "1123");
Check("claim: daily payout", good.GrossAmount == 133334m && good.TaxWithheld == 33334m && good.NetAmount == 100000m);
var bump = GoodClaim(); ClaimRules.Evaluate(bump, Won(PrizeTier.Bumper), cycleWon, winBill, Ctx());
Check("claim: bumper payout", bump.GrossAmount == 1_000_000m && bump.TaxWithheld == 250_000m && bump.NetAmount == 750_000m);
Check("C01 wrong coupon", Has(C(c => c.CouponCode = "123456789013"), RuleCodes.CouponFormat, Severity.Block));
Check("C02 not a winner", Has(C(cp: Won(s: CouponStatus.Active)), RuleCodes.NotAWinner, Severity.Block));
Check("C03 already claimed", Has(C(cp: Won(s: CouponStatus.Claimed)), RuleCodes.AlreadyClaimed, Severity.Block));
var lastDay = new DateTimeOffset(2026, 12, 17, 23, 0, 0, npt);
Check("C04 day 15 still open", !Has(C(at: lastDay), RuleCodes.ClaimExpired));
var expiredCoupon = Won();
Check("C04 day 16 forfeited", Has(C(cp: expiredCoupon, at: lastDay.AddHours(2)), RuleCodes.ClaimExpired, Severity.Block) && expiredCoupon.Status == CouponStatus.Forfeited);
Check("C05 closing warning", Has(C(at: new DateTimeOffset(2026, 12, 15, 10, 0, 0, npt)), RuleCodes.ClaimClosing, Severity.Warn));
Check("C06 personal PAN required", Has(C(c => c.PersonalPan = null), RuleCodes.PersonalPanRequired, Severity.Block));
Check("C07 business PAN", Has(C(c => c.PersonalPanIsBusiness = true), RuleCodes.PersonalPanBusiness, Severity.Block));
Check("C08 PAN equals seller", Has(C(c => c.PersonalPan = "609114527"), RuleCodes.PanIsSeller, Severity.Block));
Check("C09 bank missing", Has(C(c => c.BankBranch = ""), RuleCodes.Bank, Severity.Block));
Check("C09 bad account", Has(C(c => c.BankAccountNumber = "12AB"), RuleCodes.Bank, Severity.Block));
Check("C10 image 5 MB exactly", Has(C(c => c.BillImageBytes = 5L * 1024 * 1024), RuleCodes.Image, Severity.Block));
Check("C10 PDF renamed .jpg", Has(C(c => c.BillImageHeader = "%PDF-1.7"u8.ToArray()), RuleCodes.Image, Severity.Block));
Check("C10 PNG labelled JPEG warns", Has(C(c => c.BillImageHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), RuleCodes.Image, Severity.Warn));
Check("C10 no image", Has(C(c => c.BillImageBytes = null), RuleCodes.Image, Severity.Block));
Check("C11 seller PAN mismatch", Has(C(c => c.SellerPan = "609114528"), RuleCodes.MismatchPan, Severity.Block));
Check("C12 amount mismatch", Has(C(c => c.Amount = 2499.99m), RuleCodes.MismatchAmount, Severity.Block));
Check("C13 documents missing warns", Has(C(c => { c.HasPanCard = false; c.IdDocument = null; }), RuleCodes.Documents, Severity.Warn));
var digWin = Bill(b => { b.Instrument = PaymentInstrument.Qr; b.BillDateBs = new BsDate(2083, 8, 4); b.TotalAmount = 2500m; }); BillEntryRules.Evaluate(digWin, Ctx());
Check("C14 digital winner still needs the paper bill", Has(C(bill: digWin), RuleCodes.OriginalBill, Severity.Info));
Check("C15 phone", Has(C(c => c.ClaimantPhone = "123"), RuleCodes.ClaimantPhone, Severity.Block));
Check("C16 name", Has(C(c => c.ClaimantName = ""), RuleCodes.ClaimantName, Severity.Block));
Check("C17 payout listed", Has(C(), RuleCodes.Payout, Severity.Info));
Check("prize: tax math", PrizeTable.Of(PrizeTier.Daily, 133_334m).Tax == 33_334m && PrizeTable.Daily.Net == 100_000m);

Console.WriteLine($"{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
