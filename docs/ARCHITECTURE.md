# Purskar — Architecture

Nepal bill-coupon and spending tracker. This document merges the **Purskar spec** (product scope, adapters, infrastructure)
with the parts of the **BillBox** prototype that already work (assisted IRD autofill with coupon capture, on-device OCR,
bill reminders, offline bill vault, claim flow).

Status: **proposal for review.** Nothing in the "Target" column is built yet; "From BillBox" marks code that exists and will be ported.

---

## 1. Decisions taken

| # | Decision | Why |
|---|---|---|
| D1 | **Backend: ASP.NET Core (.NET 8 LTS, runs on newer)**, EF Core + PostgreSQL | Team's strongest stack; BillBox API already in .NET |
| D2 | **One UI for web, iOS and Android**, wrapped by **Capacitor** | One codebase instead of Expo + Next.js; BillBox already runs this way on iPhone |
| D3 | **OCR: two passes.** On-device Tesseract (offline, instant) + server **Python FastAPI** service (PaddleOCR / Tesseract) for per-field confidence | Works offline on low-end phones; server pass improves accuracy when online |
| D4 | **Online payments: scan the merchant's QR, hand off to the user's wallet/bank app.** In-app eSewa checkout only for onboarded partner shops | Works with every shop today without partnerships |
| D5 | **Every external system behind an interface**, selected by config, with a mock for development | Spec §2/§6; IRD access not approved yet |
| D6 | **No CAPTCHA/OTP/rate-limit bypass, no scraping behind logins.** IRD submission is user-driven (assisted) until official access exists | Spec §2; legal and ethical |

Open choice (see PLAN.md, Q1): UI framework for the shared app. Recommendation: **React + Vite + TypeScript + Tailwind + shadcn/ui**,
replacing BillBox's vanilla JS; the spec's Next.js features (landing page, dashboard, admin) become routes of the same app.

---

## 2. System overview

```
 ┌──────────────── Client (one codebase: React + Vite + TS) ─────────────────┐
 │  Browser (web dashboard, admin)      iOS / Android via Capacitor           │
 │  • OCR pass 1: Tesseract (eng+nep) offline     • Camera, push, deep links  │
 │  • Offline queue + bill vault (IndexedDB)      • IRD in-app WebView (assisted autofill)
 │  • QR scanner → wallet handoff                 • Secure token storage      │
 └───────────────▲───────────────────────────────────────────────────────────┘
                 │ HTTPS, bearer session
 ┌───────────────┴──────────── api (ASP.NET Core) ───────────────────────────┐
 │ Auth (phone OTP) · Receipts · Coupons · Expenses · Payments · Draws/Matches │
 │ Admin · Notifications · OpenAPI · rate limiting · audit log                 │
 │ Interfaces: IIrdAdapter · IOcrProvider · ICouponSource · IWinnerFeed ·      │
 │   IPaymentProvider · ISmsSender · INotificationChannel · IExpenseClassifier │
 │   · IBsCalendar · IObjectStore                                              │
 └──────┬──────────────┬───────────────┬──────────────┬──────────────────────┘
        │              │               │              │
  ┌─────▼─────┐  ┌─────▼─────┐  ┌──────▼──────┐ ┌─────▼──────────────────┐
  │ PostgreSQL│  │  MinIO    │  │ ocr (Python │ │ worker (.NET + Hangfire│
  │ (EF Core) │  │ (S3, AES) │  │  FastAPI)   │ │  on Postgres)          │
  └───────────┘  └───────────┘  └─────────────┘ │ winner feeds, matching,│
                                                 │ notifications, IRD     │
  ┌──────────────────────┐                       │ retry queue, cleanup   │
  │ mock-ird (.NET)      │◄──────────────────────┤                        │
  │ form page, coupons,  │                       └────────────────────────┘
  │ winner list publishing│
  └──────────────────────┘
```

`docker compose up` runs: **api, worker, ocr, postgres, minio, mock-ird, web** (the built client served by nginx).
Redis is **not required**: Hangfire stores jobs in Postgres, and rate limiting uses ASP.NET Core's built-in limiter.
(Spec named BullMQ + Redis; Hangfire is the .NET equivalent and ships a job dashboard the admin panel can link to.)

### Repository layout (monorepo)
```
apps/
  api/            ASP.NET Core API          (from BillBox: auth, loop, claim pack, eSewa ePay)
  worker/         .NET Worker + Hangfire    winner feeds, matching, notifications, IRD queue
  mock-ird/       .NET minimal API          fake IRD form + coupons + winner lists
  ocr/            Python FastAPI            OcrProvider: paddle | tesseract | cloud stub
  client/         React + Vite + TS         web + Capacitor shell (ios/, android/)
packages/
  contracts/      OpenAPI spec → generated TS client + C# DTO checks
docs/             ARCHITECTURE · PLAN · ASSUMPTIONS · IRD_APPROVAL · PRIVACY
deploy/           docker-compose.yml, nginx, .env.example, seed
.github/workflows CI: dotnet build/test, pytest, client lint/typecheck/test, Playwright
```
(pnpm workspaces manage `client` and `contracts`; .NET projects live in one `Purskar.sln`.)

---

## 3. Integration interfaces

All live in `apps/api/Integrations/`, are chosen by configuration, and wrap calls with **timeouts, retries (Polly) and a circuit breaker**.
Each has a **mock** used in development and tests.

### 3.1 `IIrdAdapter` — config `Ird:Mode` = `assisted` (default) | `official_api` | `mock`
```csharp
public interface IIrdAdapter
{
    // Returns either a coupon (official/mock) or "RequiresUser" with the prefill payload (assisted).
    Task<IrdSubmission> SubmitAsync(BillRegistration bill, CancellationToken ct);
    Task<IrdCouponStatus?> LookupCouponAsync(string couponNumber, CancellationToken ct); // official only
}
```
| Mode | How it works |
|---|---|
| `assisted` | Server validates and returns the prefill. The **client** opens prize.ird.gov.np in an in-app WebView, injects BillBox's autofill (label matching, English + Nepali), the **user** checks the fields, solves any CAPTCHA/OTP and submits. The coupon is captured from the page (or by screenshot OCR / manual entry) and posted back. *From BillBox: `ird-assist.js`.* |
| `official_api` | **Stub**: typed client, placeholder endpoints, auth config, retries, idempotency key = hash(seller PAN + bill no. + date). **Plug approved access in here**: `Integrations/Ird/OfficialApiIrdAdapter.cs`, marked `// IRD-ACCESS: …`. |
| `mock` | Calls `mock-ird`, which issues fake coupons; used by tests and local dev. |

If IRD is unreachable (official/mock), the submission is queued (`IrdSubmission.Queued`) and retried by the worker; the user is told.

### 3.2 `IOcrProvider` — config `Ocr:Provider` = `paddle` | `tesseract` | `cloud`
Two passes: **(1)** client Tesseract (eng + nep, bundled, offline) prefills instantly; **(2)** when online the image goes to `ocr`
(`POST /extract`), which returns fields with **per-field confidence**. The review screen shows both and highlights low-confidence fields.
Fields: seller name, seller PAN, bill no., date (AD/BS normalised by `IBsCalendar`), amount, VAT, payment type.
*From BillBox: the parser (`ocr.js`): buyer-PAN skipping, digit fixes, decimal commas, item-sum cross-check.* The same parser rules are mirrored in Python with shared test fixtures.

### 3.3 `IPaymentProvider` — handoff first
| Provider | Today | Later |
|---|---|---|
| `NepalQrParser` | Parse EMVCo-style NepalPay / Fonepay QR: merchant name, merchant ID, city, amount if present | — |
| `EsewaProvider`, `KhaltiProvider`, `FonepayProvider`, `BankAppProvider` | Deep-link / intent **handoff stubs** with `// TODO(partner SDK)`; after returning, the user confirms amount and merchant and an expense is logged | Official merchant/partner SDKs |
| `EsewaEpayCheckout` | *From BillBox:* in-app eSewa ePay v2 checkout for **onboarded partner shops** (per-shop merchant credentials, status-API verification, `billbox://` return) | — |

### 3.4 `ICouponSource` — coupons from online payments
`ManualImport` (paste or screenshot of the wallet's coupon/notification → OCR), `EsewaEpay` (transaction from our checkout), plus an adapter slot for official data feeds.

### 3.5 `IWinnerFeed` — config `Winners:Feeds` = `mock`, `html_page_watcher`, `manual_upload`
- `mock`: reads `mock-ird`'s published lists.
- `html_page_watcher`: reads **public** announcement pages only; respects robots.txt, caches with ETag/Last-Modified, low frequency (default every 6 h), identifies itself with a contact User-Agent. No logins.
- `manual_upload`: admin uploads CSV / XLSX / PDF; the parser produces `Draw` + `WinningCoupon` rows and lists unparsed lines for review.

### 3.6 Others
`ISmsSender` (console in dev; Sparrow/Aakash SMS later) · `INotificationChannel` (push via FCM/APNs, SMS, email) ·
`IExpenseClassifier` (rules on merchant name → optional ML/LLM classifier) · `IBsCalendar` (BS↔AD from a versioned data table) ·
`IObjectStore` (MinIO/S3, app-level AES-GCM envelope encryption).

---

## 4. Main flows

**Cash bill → coupon (core).** Pay Cash (merchant, amount) → reminder to collect the bill *(BillBox)* → capture (camera with
edge detection, or gallery) → OCR pass 1 (device) + pass 2 (server) → review with confidence → validate (> NRs 100, date window,
duplicate = seller PAN + bill no. + date) → `IIrdAdapter.SubmitAsync` → coupon saved with the receipt → expense created.

**QR payment.** Scan → `NepalQrParser` → choose wallet → handoff → user confirms → expense logged → coupon via `ICouponSource`
(wallet payments are auto-entered by IRD; the coupon number is imported when the user has it).

**Winners.** Worker polls feeds → new `Draw` → matching engine (indexed query on `couponNumber` within the fiscal year) →
`Match` rows (unique on coupon + draw, so re-runs are idempotent) → notifications → *(BillBox)* claim flow: deadline,
document checklist, claim-pack PDF.

---

## 5. Data model (EF Core, PostgreSQL)

| Entity | Key fields |
|---|---|
| User | phone, name, language, role (user/admin), createdAt, deletedAt |
| Session, OtpChallenge | *(from BillBox)* token hash, expiry; code hash + salt, attempts |
| Receipt | userId, imageKey (encrypted), status, sellerName, sellerPan, billNo, dateAd, dateBs, amount, vat, payMethod, per-field confidence (jsonb), sha256 |
| Coupon | userId, source (cash/online), couponNumber, billRef, amount, fiscalYearBs, receiptId, status (pending/won/lost), ticketSource |
| IrdSubmission | receiptId, mode, status (requires_user/queued/submitted/failed), attempts, idempotencyKey, lastError |
| Payment | *(from BillBox)* provider, merchant, amount, gateway status/ref/raw, returnUrl |
| Expense | userId, amount, merchant, category, paymentMethod, date, source (receipt/payment/manual) |
| Merchant | name, PAN, QR merchant ID, category hint, eSewa merchant credentials (secrets in vault) |
| Draw, WinningCoupon | date, fiscalYearBs, sourceRef, feed; drawId, couponNumber, prize |
| Match | couponId, drawId, prize, notifiedAt; **unique (couponId, drawId)** |
| Claim | *(from BillBox)* matchId, deadline, checklist, claimedAt |
| Reminder | *(from BillBox)* paymentId, dueAt, sentAt |
| Notification, DeviceToken, AuditLog | channel, status; platform, token; actor, action, entity, at |

Indexes: `Coupon(couponNumber, fiscalYearBs)`, `Receipt(userId, sellerPan, billNo, dateAd)` unique (duplicate detection),
`WinningCoupon(couponNumber)`.

---

## 6. Non-functional

- **Privacy:** minimal PII (phone, name, plus what the IRD form needs); receipt images encrypted at rest; export and delete endpoints
  *(delete exists in BillBox)*; OTPs and full receipt data never logged; audit log; privacy policy template for Nepal
  (Individual Privacy Act 2075) in `docs/PRIVACY.md`.
- **Reliability:** Polly timeouts/retries/circuit breakers; IRD and notification work queued in Hangfire; the app degrades to
  "queued, we'll keep trying" instead of failing.
- **Security:** rate limits on OTP, login and upload; signed short-lived links *(BillBox `LinkSigner`)*; secrets via environment/user-secrets only.
- **Low-end phones / bandwidth:** client compresses images (≤ 1600 px JPEG); offline capture queue; OCR works without a network.
- **Testing:** unit (OCR parsing fixtures shared by JS and Python, BS/AD, duplicates, matching), integration against `mock-ird`,
  Playwright e2e (login, receipt review, admin winner upload).

---

## 7. Where BillBox code goes

| BillBox piece | New home |
|---|---|
| Phone OTP, sessions, account deletion (`Auth.cs`) | `apps/api/Auth` (EF Core instead of JsonStore) |
| eSewa ePay checkout, per-shop merchants, status API (`Esewa.cs`, `PaymentEndpoints.cs`) | `Integrations/Payments/EsewaEpayCheckout` |
| Loop: entries, reminders (`Loop.cs`) | Domain services: `ReceiptService`, `CouponService`, `ReminderJob` |
| Draw calendar (`DrawCalendar.cs`) | Replaced by `IBsCalendar` + configured draw schedule |
| Claim pack PDF, signed links (`ClaimPack.cs`) | `apps/api/Claims` |
| OCR parser (`ocr.js`) + bundled Tesseract | `apps/client/src/ocr` + mirrored rules in `apps/ocr` |
| IRD autofill (`ird-assist.js`) | `apps/client/src/ird/assisted` (client half of `IIrdAdapter` assisted mode) |
| Native notifications, camera, deep links (Capacitor) | `apps/client` Capacitor shell |
| JsonStore | Dropped (PostgreSQL) |
