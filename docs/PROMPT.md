# Build "BillBox": eSewa payment → receipt reminder → scan & upload

## Context
Nepal's Taxpayer Incentive Prize Program 2083 (IRD) turns purchases over Rs 100 into draw entries.
Wallet/QR payments are entered automatically, but a winner must present the ORIGINAL VAT/PAN bill
within the claim window. People lose bills. BillBox makes sure every payment ends with a scanned,
stored bill, and feeds the later claim-pack / vault features.

## Goal
User pays through eSewa from BillBox → the app sends a phone notification reminding them to
take the bill → tapping the notification deep-links straight into the document scanner,
pre-linked to that payment → the bill is scanned, fields extracted, confirmed and uploaded.

## Stack
- Mobile: Flutter (Android first, then iOS)
- Backend: ASP.NET Core 8 Web API, PostgreSQL (EF Core), S3-compatible object storage
- Push: Firebase Cloud Messaging (server backup) + on-device local notifications (primary)

## Core flow
1. Pay screen: pick/enter merchant (name + seller PAN), amount (> Rs 100 hint), remarks.
2. Backend creates a Payment (status Initiated) with a unique transaction_uuid and signs the
   eSewa ePay v2 request server-side (HMAC-SHA256, base64, over
   `total_amount,transaction_uuid,product_code`). The secret NEVER ships in the app.
3. App opens eSewa ePay checkout (sandbox: product_code `EPAYTEST`) in a webview/custom tab.
4. On success redirect, the app DOES NOT trust the redirect: backend calls the eSewa
   transaction-status API and only marks the payment Completed when it says COMPLETE.
5. Immediately on Completed: schedule a local notification
   "Get your bill from {merchant} — tap to scan it", payload `billbox://scan?payment={id}`.
6. Tapping the notification opens the Scanner screen for that payment (cold start and warm start
   both handled). Scanner: ML Kit Document Scanner (Android) / VisionKit (iOS): auto edge detect,
   crop, deskew; then on-device text recognition prefills bill no., seller PAN (9 digits),
   amount and date (BS and AD). User confirms/edits, ticks "I'll keep the original".
7. Upload: request a pre-signed URL, upload JPEG, send metadata + SHA-256 hash; payment moves to
   ReceiptSaved and all pending reminders for it are cancelled.

## Reminders
- Escalation if not scanned: +0, +30 min, +3 h, next day 09:00 (Asia/Kathmandu). Max 4.
- Cancel on scan. "Snooze 30 min" and "No bill given" actions on the notification.
- FCM push from backend as fallback if the device-local schedule was lost (reinstall, reboot).

## Also support
- "Scan a cash bill" (no payment): same scanner; then show the prize.ird.gov.np registration
  steps with copy buttons for bill no., seller PAN, amount (no IRD API exists — no scraping/auto-submit).
- Android only, opt-in: NotificationListenerService filtered to the eSewa app to detect payments
  made outside BillBox (shop QR) and trigger the same reminder. iOS fallback: share-sheet / "I just paid" quick action.

## Data model
Payment(id, userId, merchantName, sellerPan, amount, transactionUuid, refId, status, paidAt)
Receipt(id, paymentId?, billNo, sellerPan, amount, billDateBs, billDateAd, imageKey, sha256, keptOriginal, createdAt)
Reminder(id, paymentId, sequence, dueAt, sentAt, cancelledAt)

## API
POST /payments (create + signed ePay fields) · POST /payments/{id}/verify · GET /payments?status=
POST /receipts/upload-url · POST /receipts · GET /receipts/{id} · POST /devices (FCM token)

## Non-functional
JWT auth; images encrypted at rest; no PAN or bill data in URLs or logs; idempotent verify;
offline queue for uploads; Nepali + English UI; clear "not affiliated with IRD or eSewa" labelling.

## Acceptance
- Payment completed → notification within 2 s; tapping it opens the scanner bound to that payment.
- Scanning cancels every pending reminder for that payment.
- Redirect without COMPLETE status never creates a Completed payment.
- Cash bill path ends on the IRD registration helper with copyable fields.

## Out of scope (v1)
Claim-pack generation, vault linking, representative claims, winners-list matching.
