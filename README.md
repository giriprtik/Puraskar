# BillBox

One closed loop for Nepal's IRD Taxpayer Incentive Prize, with **two ways in**:

1. **Pay through a gateway (eSewa).** Pay a partner shop in BillBox. eSewa opens in a secure in-app browser, and the money goes to **the shop's own eSewa merchant** (so IRD sees the right seller PAN). The server verifies the payment with eSewa's status API and stores what eSewa reports (reference, transaction code, raw response); the app comes back via `billbox://payment/<id>` (or re-checks with eSewa when the browser closes). The eSewa transaction is the draw ticket, and a reminder makes sure you collect the paper bill.
2. **Upload a receipt.** Paid with cash, card or another wallet? Photograph the bill. **On-device OCR** (Tesseract, English + Nepali, bundled and offline) reads the fields IRD asks for: invoice no., seller PAN (skipping the buyer's), date in AD and/or BS, total (cross-checked against the item lines), payment type and shop name. Wallet/QR payments are entered automatically; cash/card bills get **assisted IRD registration**: prize.ird.gov.np opens in the app with the form filled in, you tap IRD's button, and BillBox captures the coupon number.

Both end in the same place: a saved bill → draw entry → result → claim (countdown, document checklist, **claim-pack PDF**).

Accounts: **phone number + SMS code** (one-time codes; in development the code is shown on screen and logged, no SMS sent). Every user only sees their own data, and can delete their account in the app.

ASP.NET Core minimal API (no NuGet packages) + a web app that also ships **bundled inside the iPhone/Android app** (`mobile/`, Capacitor 9).

## Run it

Requires the .NET 8 SDK (or newer).

```bash
# Test mode (default): no eSewa. "Pay" shows an Approve sheet inside BillBox.
dotnet run --project src/BillBox.Api --launch-profile test

lsof -ti tcp:5080 | xargs kill
cd ~/Desktop/BillBox6/src/BillBox.Api && dotnet run --launch-profile phone
```
Open http://localhost:5080. Port busy? Add `--urls http://localhost:5090`.

| Profile | Payments | Use it for |
|---|---|---|
| `test` | Approved inside the app | Testing bills, reminders, entries and claims |
| `phone` | Same as `test`, listening on your Wi-Fi | The Android app or a phone browser |
| `mock` | Local page imitating eSewa's redirect + signed callback | Testing the redirect/verification code path |
| `phone-mock` | Like `mock`, listening on your Wi-Fi | The full eSewa round trip on the phone |
| `sandbox` / `phone-sandbox` | eSewa's UAT environment (ID 9806800001, password Nepal@123, token 123456) | Real eSewa test payments |

In Test mode, tap **Test mode · tools** on Home to fire the next reminder immediately or wipe all data.

### Try the whole loop (about 3 minutes)
0. **Sign in:** any Nepali mobile number (e.g. 9841234567) → the 6-digit code is pre-filled in development → add your name.
1. **Pay with eSewa** → pick a shop → Rs 450 → **Approve payment**. The paid screen shows what the gateway verified.
2. About 2 s later a **notification** says "Get your bill from …". Tap it.
3. The scanner opens for that payment with seller PAN, amount and date filled in. Capture or choose a photo (*Read text* tries OCR), then **Save bill**. Reminders for that payment stop.
4. Open the activity row → **Draw entry** → *My ticket won* → tick the claim checklist → *I've submitted my claim*.
5. **Upload a receipt** → choose *Cash* → save → copy the fields for prize.ird.gov.np → paste any coupon number → entered. Choose *Wallet app* or *QR scan* instead and it's entered straight away.
6. On a won entry, **Open claim pack (PDF)**. **Me** has your name, server address, sign out and *Delete account*.

### On your phone
- **iPhone or Android app (UI bundled, native notifications, camera):** see [`mobile/README.md`](mobile/README.md).
- **No build, browser install:** run the `test` profile, then `cloudflared tunnel --url http://localhost:5080` (or `ngrok http 5080`). Open the https URL on the phone → browser menu → *Add to Home screen*. HTTPS is what enables notifications and the live camera.

## Configuration (`src/BillBox.Api/appsettings.json`)

| Key | Meaning |
|---|---|
| `Esewa:Mode` | `Test` (default), `Mock`, `Sandbox` or `Production`. Test-mode `/api/dev/*` routes return 404 in every other mode |
| `Esewa:ProductCode`, `SecretKey`, `FormUrl`, `StatusUrl` | ePay v2 merchant settings. The values shipped are eSewa's public **test** ones. Keep production secrets in user-secrets or environment variables, never in the repo. |
| `Reminders:Offsets` | Delays after payment, e.g. `["00:00:02","00:30:00","03:00:00","1.00:00:00"]` for production |
| `Reminders:SnoozeMinutes` | Snooze length |
| `Prize:MinimumAmount` | A purchase must be **more** than this to enter (100) |
| `Prize:ClaimWindowDays` | 15 in most sources. One bank FAQ says 5, so confirm with IRD. |
| `Prize:ClaimChecklist` | Documents for the claim |
| `Prize:Merchants` | Onboarded shops (sample data) |

**Draw dates.** Official periods follow Nepali-calendar half-months (e.g. Shrawan 1–15, 2083 = 17–31 Jul 2026). Copy `src/BillBox.Api/App_Data_sample/draw-calendar.json` to `src/BillBox.Api/App_Data/` and add the official periods. Dates not covered there are estimated by AD half-month and labelled "estimated" in the app.

Data lives in `src/BillBox.Api/App_Data/` (`billbox.json` plus `receipts/`). Delete the folder to reset.

## API

| Method | Path | |
|---|---|---|
| GET | `/api/config` | mode, rules, merchants |
| POST | `/api/payments` | `{merchantId, amount}` → signed ePay form |
| GET | `/pay/{id}/start?…` | signed launch page (in-app browser) that auto-posts the checkout form to eSewa |
| GET | `/esewa/success?data=` | verify signature with the shop's merchant secret → status API → complete → entry + reminders |
| GET | `/pay/done/{id}` | return page that hands back to the app (`billbox://payment/<id>`) |
| GET | `/esewa/failure?uuid=` | mark failed |
| POST | `/mock-esewa` | Mock mode checkout page |
| POST | `/api/dev/payments/{id}/complete` · `/api/dev/reminders/now` · `/api/dev/reset` | Test mode only |
| GET | `/api/payments/{id}/reminders` | pending reminders (the Android app schedules them natively) |
| GET | `/api/reminders/due` | due reminders (collapsed per payment) |
| POST | `/api/payments/{id}/snooze` · `/no-bill` | |
| POST | `/api/receipts` | multipart: image, billNo, sellerPan, amount, billDate, keptOriginal, paymentId or merchantName |
| GET | `/api/receipts/{id}/image` | |
| POST | `/api/auth/otp` · `/api/auth/verify` | phone sign-in → bearer token (all `/api/*` below need `Authorization: Bearer …`) |
| GET/PUT/DELETE | `/api/me` · POST `/api/auth/logout` | profile, delete account and data, sign out |
| GET | `/api/payments/{id}` · POST `/api/payments/{id}/verify` | payment with gateway details · ask eSewa again |
| POST | `/api/entries/{id}/claim-pack` → GET `/claim-pack/{id}?…` | 10-minute signed link to the claim-pack PDF |
| GET | `/api/feed` | home activity |
| GET | `/api/entries` · `/api/entries/{id}` | by draw period |
| POST | `/api/entries/{id}/coupon` · `/won` · `/checklist` · `/claimed` | entry lifecycle |

## Code map

```
src/BillBox.Api/
  Program.cs            wiring
  Domain.cs             Payment, Receipt, Entry, Reminder, options
  Auth.cs               phone OTP, sessions (bearer tokens, hashed), account deletion, ISmsSender
  Loop.cs               the closed loop: gateway path and upload path
  ClaimPack.cs          signed links + dependency-free claim-pack PDF
  Esewa.cs              ePay v2 signing, callback verification, status API, mock
  DrawCalendar.cs       purchase date → draw period (official file or estimate), Nepal time
  JsonStore.cs          file store behind one gate; rolls back a failed write
  *Endpoints.cs         payments, receipts, entries, dev (Test mode)
  wwwroot/              app (index.html, app.js, app.css, sw.js, manifest)
    ocr.js              offline bill reader + parser for IRD's fields
    ird-assist.js       IRD in-app autofill panel + coupon capture
    vendor/tesseract/   OCR engine and English/Nepali language data (bundled, ~13 MB)
mobile/                 Capacitor Android shell + native notifications
```

## What is real and what isn't

- **Real:** ePay v2 signing and verification, the status-API check, idempotent callbacks, bill storage with SHA-256, the reminder schedule, the entry lifecycle, the camera, notifications and deep link.
- **Reminders arrive while the app is open or in a background tab** (it polls every 15 s). Delivery to a closed app needs Web Push or, in the mobile build, FCM. The server-side schedule is already in place for that.
- **Results are not fetched automatically.** IRD has no public results API, so the user marks a win. Add an `IWinnerSource` adapter if an official feed appears.
- **Payments only reach onboarded merchants.** ePay pays *your* merchant account, so a real closed loop needs shops onboarded (settlement to them) or a payment-facilitator arrangement. QR payments made inside the eSewa app itself sit outside this loop. Android could catch those through a notification listener in the mobile build.
- **Storage:** `JsonStore` (one JSON file + bill images in `App_Data/`), with every record tagged by user. It is for testing; swap in EF Core + PostgreSQL or SQLite for production. The delegates in `Loop.cs` map directly onto a transaction.

Not affiliated with IRD or eSewa. Confirm every program rule against the official procedure (करदाता प्रोत्साहन उपहार कार्यक्रम सञ्चालन कार्यविधि, २०८३).


## Reading bills (Receipt Digitizer, built in)

`src/BillBox.ReceiptScan` is the Receipt Digitizer's reader, running inside the BillBox server:
photo → vision model (Gemini first, then any other provider with a key) → every field normalised (Devanagari digits,
BS/AD date, PAN) → shop template → checks → **Verified / Needs review / Rejected**, with a duplicate check against saved bills.

- Turn it on with a Gemini key: `dotnet user-secrets set "Ocr:GeminiApiKey" "<key>"` in `src/BillBox.Api`
  (or set `GEMINI_API_KEY`; other providers: `GROQ_API_KEY`, `ANTHROPIC_API_KEY`, `OPENROUTER_API_KEY`). Order and models: `ReceiptScan` in `appsettings.json`.
- Without a key the app reads bills on the device (printed English/Nepali) and you fill in the rest.
- The review screen shows every field: shop (Nepali and English name, address, PAN/VAT, phones), bill (number, type,
  BS and AD date, payment, warranty), items, totals (subtotal, discount, service charge, VAT, advance, grand total)
  and any other printed fields, next to the photo (zoom, rotate, **Fields** shows where PAN/bill no./date/total were found).
  Edits are re-checked on the server. Typing the BS date fills in the AD date and the other way round (exact calendar).
- Everything confirmed is saved with the bill (`Receipt.Details`) and comes back when you edit it.
- Shop templates: `templates/*.json`. Self-tests: `cd tests/BillBox.ReceiptScan.SelfTests && dotnet run` (40 cases).

## IRD programme rules (BillBox.Lottery)

`src/BillBox.Lottery` holds the Taxpayer Incentive Gift Programme 2083 rules as plain C#: entities (`BillEntry`, `Coupon`,
`DrawCycle`, `Claim`), bill / cash-form / claim validation, BS-fortnight draw cycles and edge-case handlers.
The API uses it for `GET /api/entries/{id}/rules`, `POST /api/entries/{id}/claim/check`, `GET /api/lottery/cycles` and
`GET /api/lottery/prizes`; the bill page shows the result as "IRD rules check" next to the digital bill.

- Rule list and edge cases: `docs/VALIDATION_MATRIX.md`
- Target Postgres schema: `docs/db/schema.sql`
- Tests: `dotnet run --project tests/BillBox.Lottery.Tests`
