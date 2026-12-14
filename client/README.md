# BillBox client (React + Vite + TypeScript)

One codebase for the browser and the iOS/Android app (Capacitor). `npm run build` writes into `src/BillBox.Api/wwwroot`, so the .NET server serves it and `mobile/` bundles it.

```bash
cd client
npm install
npm run dev        # http://localhost:5173, proxies /api to the server on :5080
npm test           # parser, eligibility and date tests (vitest)
npm run build      # typecheck + build into ../src/BillBox.Api/wwwroot

cd ../mobile
npm run sync       # copy the build into the app and sync Capacitor (needs Node 24+)
npm run ios        # or: npm run android
```

| Folder | What's there |
|---|---|
| `src/lib/api.ts` | fetch wrapper: bearer token, offline error, `cached()` offline vault |
| `src/lib/parse.ts` | bill parser (bill no., seller PAN, AD/BS date, total, payment type), IRD eligibility, fiscal year |
| `src/lib/ocr.ts` | tesseract.js, English + Nepali, models in `public/vendor/tesseract` |
| `src/lib/ird.ts` | assisted enrolment on prize.ird.gov.np (labels from the live form), coupon capture |
| `src/lib/camera.ts` | native camera / file input, photo compression |
| `src/screens/` | Login, Home (bills by fiscal year), AddBill (photo → read → check → save), Entry (coupon, IRD), Me |

The old vanilla UI is kept in `../legacy-ui/` until the payment screens are ported.
