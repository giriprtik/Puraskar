# Validation matrix — IRD Taxpayer Incentive Gift Programme 2083

Code: `src/BillBox.Lottery` (rules `Rules.cs`, edge cases `EdgeCases.cs`, cycles `Calendar.cs`).
Tests: `tests/BillBox.Lottery.Tests` (`dotnet run --project tests/BillBox.Lottery.Tests`), one or more cases per row.
DB: `docs/db/schema.sql` constraint noted where the rule is also enforced in the database.
API: `GET /api/entries/{id}/rules`, `POST /api/entries/{id}/claim/check`, `GET /api/lottery/cycles`, `GET /api/lottery/prizes`.

Severity: **Block** = entry/claim rejected · **Warn** = user must confirm · **Info** = shown, no action.
Stage: **Bill** = any saved bill · **Cash form** = before opening prize.ird.gov.np · **Claim** = claim pre-check.

## Bill eligibility

| Code | Rule | Field | Stage | Severity | Edge cases handled | DB |
|---|---|---|---|---|---|---|
| E01_AMOUNT_REQUIRED | Total present | totalAmount | Bill | Block | — | NOT NULL |
| E02_AMOUNT_NOT_ABOVE_100 | Total **> NPR 100** (100.00 fails, 100.01 passes) | totalAmount | Bill | Block | EC-04 "1,33,334.00", "रु. १,२००/-", paisa rounding | ck_eligible |
| E03_AMOUNT_PRECISION | Rounded to 2 dp, half away from zero | totalAmount | Bill | Info | 150.005 → 150.01 | numeric(12,2) |
| E04_SELLER_PAN_FORMAT | Seller PAN = 9 digits | sellerPan | Bill | Block | EC-01/02 Devanagari digits, spaces, dashes, boxes | CHECK regex |
| E05_SELLER_PAN_PLACEHOLDER | Not 000000000 / 111111111 / 123456789 | sellerPan | Bill | Block | EC-03 | — |
| E06_NOT_PAN_VAT_INVOICE | Cash memo / estimate don't count | invoiceKind | Bill | Block | — | ck_eligible |
| E07_INVOICE_KIND_UNKNOWN | Document type unread | invoiceKind | Bill | Warn | Abbreviated tax invoice accepted | — |
| E08_GOVERNMENT_SELLER | Government / public institution invoice | sellerCategory | Bill | Block | EC-10 नगरपालिका, ministry, नेपाल सरकार | ck_eligible |
| E09_EXCLUDED_CATEGORY | Telecom, internet, electricity, vehicles/transport equipment, airline tickets | sellerCategory | Bill | Block | EC-10 English/romanised/Devanagari keywords; explicit category wins | ck_eligible |
| E10_B2B_PURCHASE | Business buyer | buyerIsBusiness | Bill | Block | EC-11 M/s, Pvt. Ltd, Traders, प्रा.लि. | ck_eligible |
| E11_BUYER_PAN_PRESENT | Buyer PAN without business name | buyerPan | Bill | Warn | EC-11 individuals have PANs too | — |
| E12_OUTSIDE_NEPAL | Purchase inside Nepal | countryCode | Bill | Block | — | ck_eligible |
| E13_FOREIGN_CURRENCY | Bill in NPR | currencyCode | Bill | Block | — | ck_eligible |
| E14_BILL_DATE_REQUIRED | Date present | billDate | Bill | Block | EC-08 BS-only or AD-only bills (other calendar derived) | NOT NULL |
| E15_BILL_DATE_FUTURE | Not after today (Nepal) | billDate | Bill | Block | EC-09 server in UTC; today's bill allowed | — |
| E16_BS_AD_MISMATCH | BS and AD agree | billDateBs | Bill | Block | EC-08 dates in the wrong field are swapped first | — |
| E17_BS_DATE_INVALID | BS day exists in that month | billDateBs | Bill | Block | Mangsir 31 when Mangsir has 29/30 days | — |
| E18_BILL_NUMBER | 1–50 chars | billNumber | Bill | Block | EC-06 trim, upper-case, inner spaces; leading zeros kept | CHECK |
| E19_DUPLICATE_BILL | Seller + bill no. + fiscal year entered once, by anyone | billNumber | Bill | Block | EC-07 numbers restart each Shrawan | ux_bill_entry_duplicate |
| E20_ONE_BILL_ONE_COUPON | No cap on entries; one coupon per bill whatever the amount | — | Bill | — | 20 bills → 20 entries | coupon.bill_entry_id UNIQUE |

## Channel and draw window

| Code | Rule | Field | Stage | Severity | Edge cases handled | DB |
|---|---|---|---|---|---|---|
| W01_DIGITAL_AUTO_ENROLLED | QR / mobile banking / wallet / card: PSP enrols, coupon in wallet/bank app | channel | Bill | Info | eSewa/Khalti/Fonepay labels mapped; closed window irrelevant | ck_auto_enrolled_digital |
| W02_DIGITAL_NOT_MANUAL | Digital payment can't be registered on the portal | channel | Cash form | Block | — | ck_pending_cash |
| W03_CASH_WINDOW_CLOSED | Cash bill registered before its fortnight ends (23:59:59 NPT of last BS day) | billDate | Bill / Cash form | Block → status Expired | EC-09; 1 min before passes, 1 min after fails | registration_closes_at |
| W04_CASH_WINDOW_CLOSING | < 48 h left | billDate | Bill | Warn | — | — |
| W05_CYCLE_UNKNOWN | Date outside the BS table | billDate | Bill | Warn | AD half-month fallback in DrawCalendar | — |
| W06_ALREADY_ENROLLED_DIGITALLY | Same bill already entered via a digital payment | channel | Cash form | Block | — | ux_bill_entry_duplicate |

## Draw cycles

| Rule | Implementation | Edge cases handled |
|---|---|---|
| Half 1 = BS 1–15, drawn BS 16 | `DrawCycleFactory.Build` | — |
| Half 2 = BS 16–end, drawn BS 1 of next month | same | 29–32-day months, Chaitra → Baishakh year change |
| Daily prizes = days in the half (15 for half 1; 14–17 for half 2) | `DailyPrizeCount` | 32-day month → 17 (spec says "15 or 16": A31) |
| 1 bumper per cycle | `BumperPrizeCount` | — |
| Announced dates override the rule | `DrawCycleOverride` / draw-calendar.json | Shrawan 1–15, 2083 drawn Shrawan 22 |
| Claim deadline = announcement + 15 days | `DrawCycle.ClaimDeadline` | not yet announced → draw date |

## Cash registration form (prize.ird.gov.np)

| Code | Rule | Field | Severity | Edge cases handled | DB |
|---|---|---|---|---|---|
| P01_PAYER_NAME | 2–100 characters, no digits | payerName | Block | Devanagari names | varchar(100) |
| P02_PAYER_MOBILE | 10 digits, 96/97/98 | payerMobile | Block | EC-05 +977, 00977, dashes; landlines rejected | CHECK regex |
| P03_PAYER_ADDRESS | District or place; province 1–7 | payerAddress | Block | free-text profile address accepted | CHECK 1–7 |
| P04_HUMAN_CHECK | Turnstile solved by the user on IRD | — | Info | never automated | — |

## Claim

| Code | Rule | Field | Severity | Edge cases handled | DB |
|---|---|---|---|---|---|
| C01_COUPON_FORMAT | 12 digits, equals the winning coupon | couponCode | Block | EC-12 spaces, dashes, Devanagari | CHECK regex |
| C02_NOT_A_WINNER | Coupon marked won with a tier | couponCode | Block | — | coupon CHECK |
| C03_ALREADY_CLAIMED | One live claim per coupon | couponCode | Block | — | ux_claim_coupon_live |
| C04_CLAIM_WINDOW_EXPIRED | Within 15 days of announcement (day 15 inclusive, Nepal date) → else Forfeited (PM Disaster Relief Fund) | deadline | Block | EC-09 23:00 NPT on day 15 passes | CHECK submitted_at ≤ deadline |
| C05_CLAIM_WINDOW_CLOSING | ≤ 3 days left, or announcement date unknown | deadline | Warn | — | — |
| C06_PERSONAL_PAN_REQUIRED | Personal PAN to claim (not to enter) | personalPan | Block | EC-02 | CHECK |
| C07_PERSONAL_PAN_IS_BUSINESS | Business PAN refused | personalPan | Block | — | — |
| C08_PAN_EQUALS_SELLER | Personal PAN ≠ seller PAN | personalPan | Block | — | — |
| C09_BANK_DETAILS | Bank, branch, account 8–20 digits | bank | Block | EC-14 dashes/spaces; only last 4 kept | bank_account_last4 |
| C10_BILL_IMAGE | Present, < 5 MB, JPG/PNG/WebP by magic number | billImage | Block (type mismatch: Warn) | EC-13 PDF renamed .jpg, PNG labelled JPEG, exactly 5 MB | CHECK |
| C11_SELLER_PAN_MISMATCH | Form PAN = winning bill's PAN | sellerPan | Block | — | — |
| C12_AMOUNT_MISMATCH | Form amount = winning bill's amount | amount | Block | paisa compare | — |
| C13_IRO_DOCUMENTS | Original bill, personal PAN card, ID (citizenship/NID/passport/licence), bank details | documents | Warn | — | — |
| C14_ORIGINAL_BILL | Paper bill required even for digital winners | documents | Info | — | — |
| C15_CLAIMANT_PHONE | 10-digit Nepali mobile | claimantPhone | Block | EC-05 | CHECK regex |
| C16_CLAIMANT_NAME | Name present | claimantName | Block | — | NOT NULL |
| C17_PAYOUT | Daily 1,33,334 − 33,334 = 1,00,000; Bumper 10,00,000 − 2,50,000 = 7,50,000 (25% TDS, rounded up) | payout | Info | 33,333.50 → 33,334 | CHECK tax = ceil(gross × 0.25) |

## Edge-case handlers (`EdgeCases.cs`)

| Id | Handler | Input → output |
|---|---|---|
| EC-01 | `AsciiDigits` | २०८३ → 2083 |
| EC-02 | `NormalizePan` | "६०९ ११४-५२७" → 609114527; 8 digits → null |
| EC-03 | `IsPlaceholderPan` | 000000000, 123456789 → true |
| EC-04 | `ParseAmount` | "रु. १,२००/-" → 1200.00; "1.2.3" → null |
| EC-05 | `NormalizeMobile` | "+977-9841234567" → 9841234567; landline → null |
| EC-06 | `NormalizeBillNumber` | " inv - 0012 " → INV-0012 |
| EC-07 | `DuplicateKey`, `FiscalYear` | PAN\|NO\|2083/84; Asar 32 → 2082/83 |
| EC-08 | `SortDates` | ("2083/08/20", "2026-12-06") → AD 2026-12-06, BS 2083/08/20 |
| EC-09 | `NepalDate`, `EndOfNepalDay` | 18:30 UTC → next Nepal day |
| EC-10 | `DetectCategory` | "Ncell" → Telecom, "महानगरपालिका" → Government |
| EC-11 | `BuyerLooksBusiness` | "ABC Traders Pvt. Ltd." → true; PAN only → unknown |
| EC-12 | `NormalizeCoupon` | "१२३४-५६७८-९०१२" → 123456789012 |
| EC-13 | `SniffImageType` | %PDF → null; RIFF…WEBP → image/webp |
| EC-14 | `NormalizeAccount`, `Last4` | "0010-1234-5678" → …5678 |

## Assumptions added

- **A29** — Nepali mobiles start 96/97/98 (NTC, Ncell, Smart).
- **A30** — Category keywords are a first pass; an explicit category on the bill wins.
- **A31** — A 32-day month's second half gets 17 daily prizes (one per day), although the spec says "15 or 16".
