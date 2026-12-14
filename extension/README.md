# BillBox helper for IRD (Brave / Chrome)

Lets BillBox in your browser (http://localhost:5080) fill a cash bill into IRD's prize form and save the coupon,
the same way the phone and Mac apps do. You still tick IRD's "Verify you are human" and tap **Generate prize coupon**.

## Install (once)
1. Open `brave://extensions` (Chrome: `chrome://extensions`).
2. Turn on **Developer mode** (top right).
3. Click **Load unpacked** and choose this `extension` folder.
4. Reload the BillBox tab.

## Use
BillBox → a cash bill → **Enrol on IRD** → **Confirm and open IRD**. IRD opens in a new tab with the form filled.
Do the security check, tap **Generate prize coupon**. The coupon is saved in BillBox and the IRD tab closes.

What it can access: only `prize.ird.gov.np` (to fill the form and read the coupon) and BillBox on localhost.

After changing `client/src/lib/ird.ts`, regenerate `ird-fill.js`: `cd client && node scripts/build-extension.mjs`.
