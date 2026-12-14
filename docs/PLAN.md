# Purskar — Plan and open questions

Milestones follow the spec (M1–M7). After each one: `docker compose up` works, tests pass, README updated.
"Ports" lists BillBox code reused in that milestone.

| Milestone | Scope | Ports from BillBox | Done when |
|---|---|---|---|
| **M1** Foundation | Monorepo (`Purskar.sln` + pnpm), docker compose (api, worker, ocr stub, postgres, minio, mock-ird, web), EF Core schema + migrations + seed, phone OTP auth, roles, rate limiting, audit log, OpenAPI → TS client, CI | Auth, sessions, delete account | Sign in on web and phone against Postgres; CI green |
| **M2** Receipts → coupons | Capture (camera, edge crop, gallery), OCR pass 1 (device) + pass 2 (FastAPI, confidence), review screen, validation + duplicates, `IIrdAdapter` (assisted / official stub / mock), offline queue, encrypted images | OCR parser + bundled Tesseract, IRD autofill, bill reminder, offline vault | Cash bill → coupon via mock IRD; assisted mode fills the real IRD page |
| **M3** Coupons & winners | Coupon list by fiscal year, `IWinnerFeed` (mock, html_page_watcher, manual_upload), matching engine, notifications (push/SMS/email), claim flow | Claim checklist, deadline, claim-pack PDF | Uploading a winner list notifies the matching user within one worker cycle |
| **M4** Expenses | Auto-expense from receipts/payments, categories (rules + classifier interface), budgets, monthly charts, search, CSV, NPR formatting | — | Monthly summary and budgets work offline-first |
| **M5** QR + handoff | NepalPay/Fonepay QR parsing, wallet/bank handoff stubs, confirm-and-log, `ICouponSource` manual import; eSewa ePay for partner shops | eSewa ePay checkout | Scan → pay in wallet → expense + coupon prompt |
| **M6** Web & admin | Landing page, dashboard, web receipt upload with copy helper, admin: draws, winner uploads, job status (Hangfire), parse errors; Nepali/English | — | Admin uploads a list and sees matches and errors |
| **M7** Hardening | Load and security review, accessibility, low-bandwidth checks, privacy policy, full docs, Playwright suite | — | Release checklist passes |

---

## Open questions (need answers before or during M1–M2)

**Product and stack**
1. **UI framework:** move the shared app to **React + Vite + TypeScript + Tailwind + shadcn/ui** (recommended), or keep BillBox's vanilla JS?
2. **Admin panel:** inside the same app behind an admin role (recommended), or a separate site?
3. **Language default:** Nepali first or English first? Should Devanagari digits be used in the UI?

**IRD** (see ASSUMPTIONS.md A1–A8)
4. Can you check the **real prize.ird.gov.np form** on your phone and send screenshots: every field, whether login (PAN/OTP) or CAPTCHA is required, and how the coupon is shown? This settles the autofill mapping and A1–A3.
5. Where are **winner lists published** (prize.ird.gov.np, ird.gov.np notices, PDF, newspaper), and in what format?
6. Does the buyer need a **personal PAN** to register a cash bill? Sources disagree.
7. Is the claim window **15 days or 5 days**? (Two sources disagree; the app will make it configurable either way.)
8. Who signs the **IRD approval letter** (company name, registration, PAN)? See IRD_APPROVAL.md.

**Wallets and payments**
9. Which wallets or banks will you **approach for partner access** first (eSewa, Khalti, Fonepay, a bank)?
10. Do wallets show users their **IRD coupon number** for auto-entered payments? If yes, where (transaction detail, SMS, notification)?
11. Should partner-shop **eSewa ePay checkout** stay in v1, or wait until shops are onboarded?

**Operations**
12. **SMS provider** for OTP and win alerts (Sparrow SMS, Aakash SMS, other)?
13. **Hosting** for the first public test: a VPS in Nepal, or cloud (Azure/AWS Mumbai)? This affects latency and data-residency wording in the privacy policy.
14. **Fiscal-year view:** one list per BS fiscal year (Shrawan–Ashadh), with past years archived. Is that right?
