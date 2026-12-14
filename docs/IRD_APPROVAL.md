# Requesting IRD partnership / API access

A template letter and checklist for asking the Inland Revenue Department for permission and technical access.
Fill in the `[brackets]`. A Nepali version of the letter is recommended for submission; keep this English one as the attachment.

---

## 1. Checklist before sending

- [ ] Company registered in Nepal (OCR registration certificate) and company **PAN/VAT** certificate
- [ ] Tax clearance certificate for the latest fiscal year
- [ ] Short product description and screenshots (sign-in, receipt review, assisted registration, coupon list)
- [ ] Data protection summary: what is collected, where it is stored, encryption, retention, deletion (from `docs/PRIVACY.md`)
- [ ] Security summary: hosting location, access control, audit logging, incident contact
- [ ] Exactly which access is requested (section 3 below), with expected volumes
- [ ] Named technical contact and authorised signatory
- [ ] Statement that the app shows it is **not** an official IRD app, and links to prize.ird.gov.np
- [ ] Optional: letter of support from a partner wallet or bank

---

## 2. Letter template

> [Date, BS and AD]
>
> The Director General
> Inland Revenue Department
> [Address], Kathmandu
>
> **Subject: Request for partnership and technical access for the Taxpayer Incentive Gift Programme, 2083**
>
> Dear Sir/Madam,
>
> [Company name] (Reg. No. [ ], PAN [ ]) is developing **[Purskar]**, a mobile and web application that helps citizens take
> part in the Taxpayer Incentive Gift Programme, 2083. The application encourages consumers to ask for and keep valid PAN/VAT
> invoices, reminds them to collect the bill after each purchase, helps them enter cash bills correctly on prize.ird.gov.np,
> keeps their coupons organised by fiscal year, and tells them when a coupon wins so the prize is claimed in time.
>
> Today the application only helps the user fill in IRD's own website, and the user submits it themselves.
> We do not bypass any verification, CAPTCHA or login, and we do not collect data from IRD systems.
>
> To serve users more reliably and reduce incorrect entries, we request:
> 1. Written confirmation that assisted entry as described above is acceptable;
> 2. Access to an **official interface (API)** for bill registration and coupon status, with a test environment;
> 3. Access to winner lists in a **machine-readable format** (or confirmation of the official publication channel);
> 4. Guidance on branding, so the application is never mistaken for an official IRD service.
>
> We will follow IRD's technical and security requirements, protect personal data under the Individual Privacy Act, 2075,
> keep audit logs, and agree to rate limits and periodic review. We are happy to present a demonstration at your convenience.
>
> Attached: company documents, product overview, data-protection and security summary.
>
> Sincerely,
> [Name], [Title]
> [Company], [Phone], [Email]

---

## 3. What to ask for (technical annex)

| Need | Detail to request |
|---|---|
| Bill registration API | Endpoint, fields (confirm: invoice no., seller PAN, date, amount, payment method, buyer name, mobile), validation rules, response with coupon number, error codes |
| Authentication | Client credentials / mTLS / API key; per-user consent model (e.g. OTP to the buyer's mobile confirmed by IRD) |
| Idempotency | Duplicate rule (seller PAN + bill no. + date?) and the error returned on duplicates |
| Coupon status | Look up whether a coupon is valid, pending or won |
| Winner data | Machine-readable list per draw (CSV/JSON), publication time, draw ID |
| Limits | Rate limits, quotas, maintenance windows |
| Test environment | Sandbox URL and test PANs/bills |
| Compliance | Data residency, retention, logging and audit expectations |

---

## 4. Where approved access plugs into the code

- `apps/api/Integrations/Ird/OfficialApiIrdAdapter.cs`: implement the `// IRD-ACCESS:` TODOs (endpoints, auth, error mapping).
- `appsettings.*.json` → `Ird:Mode = official_api`, `Ird:BaseUrl`, `Ird:ClientId` (secrets via environment variables only).
- `apps/worker/Feeds/OfficialWinnerFeed.cs`: if IRD provides machine-readable winner lists.
- Update `docs/ASSUMPTIONS.md` (A1–A9, A18) to **checked**, with the reference letter number.
