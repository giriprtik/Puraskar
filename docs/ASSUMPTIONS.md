# Assumptions

Every assumption about IRD, wallets or regulations is listed here with an ID. In code it is marked
`// ASSUMPTION: A<n> — <short text>` so `grep -rn "ASSUMPTION: A"` finds every place that depends on it.
Status: **open** (unverified), **checked** (confirmed from an official source; add the link), or **wrong** (replaced; note the fix).

## IRD — Taxpayer Incentive Gift Programme 2083

| ID | Assumption | Basis | Status |
|---|---|---|---|
| A1 | The cash-bill form at the site root asks for: BILL NO., SELLER PAN NUMBER, BILL DATE (date picker, defaults to today), BILLED TOTAL AMOUNT, NAME, MOBILE NUMBER, ADDRESS. No payment-method choice: the form is for cash bills only. | Screenshots of prize.ird.gov.np, 6 Dec 2026 | checked (re-check if the site changes) |
| A2 | prize.ird.gov.np is a browser app with no public API. Registration is done by a person in a browser. | Site serves a client-side app shell | open |
| A3 | No sign-in. A Cloudflare Turnstile human check must pass before "Generate prize coupon"; the **user** completes it; we never automate it. | Screenshots, 6 Dec 2026 | checked |
| A4 | Coupons are 12 digits. The app accepts them grouped in 3s or 4s, with spaces or dashes. | Screenshots, 6 Dec 2026; published bumper coupon | checked (length); grouping open |
| A5 | Purchases must be **more than** NRs 100, for personal use, from a PAN/VAT-registered seller. | Operating procedure as reported | open |
| A6 | Card and QR/wallet payments are entered automatically; only cash bills are enrolled manually ("This form is only for bills paid in cash"). | Screenshots, 6 Dec 2026 | checked |
| A7 | Draws run on BS half-months; the winner list is published on prize.ird.gov.np. Draw dates come from `draw-calendar.json`. | Screenshots, 6 Dec 2026 | checked (channel); dates open |
| A8 | Winners claim **online** on the site within 15 days of publication: fiscal year, coupon, PAN, amount, bill photo, name, phone, address and bank details. 25% windfall tax applies. | Screenshots, 6 Dec 2026 | checked (window, fields); tax open |
| A20 | Excluded bill types (telephone, internet, electricity, transport/vehicle, air tickets, business and government purchases, sellers without PAN) are flagged by shop-name keywords; a hint only, not a ruling. | IRD rules page | open |
| A21 | BS ↔ AD dates are converted exactly with the official month-length table (nepali-date-converter, checked day by day against bikram-sambat for 2013–2032 AD). Covers BS 2050–2089 (years below 2050 are read as AD, so "2026-08-12" is never taken for a BS date). | npm libraries | checked |
| A22 | VAT is 13% of the taxable amount (sub-total − discount); bills round to the rupee, so checks allow ±Rs 1. | VAT Act 2052 rate | checked (rate); rounding open |
| A23 | PAN and VAT registration number are the same 9 digits; there's no public checksum, so the app checks shape and PAN/VAT agreement only. IRD's own form is where a PAN is really validated. | IRD | open: ask IRD whether a PAN lookup API exists |
| A24 | Google Cloud Vision DOCUMENT_TEXT_DETECTION reads handwriting and Nepali well enough to prefill; the user confirms every field. Off by default; photos go to Google only when the user turns it on. | Google Cloud docs | open: test on real handwritten bills |
| A25 | Khalti ePayment, like eSewa ePay, pays the merchant whose key signs the request; each shop needs its own key for IRD to see it as the seller. | Khalti docs | open |
| A26 | Gemini model names change; `Ocr:GeminiModel` defaults to gemini-3.5-flash. | ai.google.dev model list, Dec 2026 | check before release |
| A9 | A single invoice can be registered only once. Duplicate key = seller PAN + bill number + date. | Wallet FAQ (Khalti) | open |
| A10 | The BS fiscal year runs Shrawan 1 to Ashadh end. Coupons are grouped per fiscal year. | Nepal's fiscal year | checked (general knowledge; add a source) |

## Calendar

| ID | Assumption | Status |
|---|---|---|
| A11 | BS↔AD conversion comes from a versioned month-length table (years 2070–2100 BS). Data must be checked against an official calendar (e.g. Nepal Panchanga Nirnayak Samiti) before release. | open |

## Wallets and payments

| ID | Assumption | Status |
|---|---|---|
| A12 | Merchant QR codes in Nepal follow an EMVCo-style payload (NepalPay QR / Fonepay); merchant name, ID and sometimes the amount can be parsed. | open: test with real QR codes from several banks and wallets |
| A13 | Wallet apps can be opened by deep link/intent, but **paying a scanned merchant QR via deep link is not publicly documented** for eSewa, Khalti or Fonepay. v1 opens the app and the user scans/pays there. | open (PLAN Q9) |
| A14 | eSewa ePay v2 sends money to the integrating merchant account; for IRD to credit the right seller, each partner shop needs its own merchant credentials. | eSewa developer docs (ePay v2) | open |
| A15 | eSewa test credentials: product code `EPAYTEST`, IDs 9806800001–5, password Nepal@123, token 123456; UAT status API at uat.esewa.com.np. | eSewa developer docs | checked (developer.esewa.com.np, Dec 2026) |
| A16 | Neither eSewa ePay's status API nor Khalti's lookup API returns the IRD prize coupon. BillBox stores the gateway reference as proof; the user can add the coupon by hand if IRD shows one. | eSewa/Khalti API docs | checked (APIs); IRD lookup open |

## Legal and privacy

| ID | Assumption | Status |
|---|---|---|
| A17 | Personal data handling follows Nepal's Individual Privacy Act 2075; we collect only phone, name and the bill fields IRD needs. | open: legal review |
| A18 | Assisted autofill (the user reviews and submits on IRD's own page in their own session) is acceptable without IRD approval; anything server-side or automated waits for approval. | open: confirm with IRD (IRD_APPROVAL.md) |
| A19 | The app must say clearly that it is not affiliated with IRD or any wallet, and link to official sources (app store policy). | Google Play "government information" policy | checked |

## A27 — Draw dates follow Nepali half-months
`// ASSUMPTION:` in `DrawCalendar.cs`. Bills dated BS 1st–15th are drawn on the BS 16th; bills dated BS 16th–month end are
drawn on the 1st of the next BS month (Kathmandu Post / B360, July 2026). Worked out from `bs-calendar.json`
(generated by `client/scripts/build-bs-calendar.mjs`) and shown as "around". Dates in `draw-calendar.json` override it,
because IRD has moved draws (Shrawan 1–15, 2083 was announced on Shrawan 22 = 7 Aug 2026).

## A28 — IRD's bill date is a picker button
`// ASSUMPTION:` in `client/src/lib/ird.ts`. The form's date is `<button class="nepali-date-trigger" aria-label="Bill Date"
aria-haspopup="dialog">Dec 11, 2026</button>`, pre-set to today, opening a calendar dialog (markup copied from the live
page, Dec 2026). BillBox opens it, moves to the bill's month (AD or BS, whichever the calendar shows) and clicks the day.
If that fails, the field is outlined amber and the user picks the date.

## A29 — Nepali mobile prefixes
`// ASSUMPTION:` in `src/BillBox.Lottery/EdgeCases.cs`. Valid mobiles are 10 digits starting 96, 97 or 98 (NTC, Ncell, Smart).

## A30 — Excluded-category keywords
`// ASSUMPTION:` in `EdgeCases.DetectCategory`. Telecom/internet/electricity/vehicle/airline/government sellers are found by
keywords in the shop name (English, romanised, Devanagari). A category set explicitly on the bill takes priority.

## A31 — Daily prizes in long fortnights
One daily prize per day of the cycle, so a 32-day month's second half (16th–32nd) gets 17, though the published text says "15 or 16".
