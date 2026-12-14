# BillBox phone app (iPhone + Android)

Capacitor 9 app with the BillBox interface **bundled inside**. It talks to the BillBox server over your Wi-Fi.
Native features: phone notifications (bill reminders, even when the app is closed), the camera, offline bill reading (OCR),
eSewa checkout in a secure in-app browser with a `billbox://` return link, and an IRD in-app browser that fills in your bill and captures the coupon.

## The server address
`www/config.js` holds it. The default is `http://192.168.1.185:5080` (your Mac). You can also change it inside the app under **Me → Server**, or on the sign-in screen.
- iPhone / real phone: your computer's Wi-Fi IP (`ipconfig getifaddr en0` on Mac, `ipconfig` on Windows)
- Android emulator: `http://10.0.2.2:5080`

## Every time you change the app's web files
```bash
cd mobile
npm run sync        # copies src/BillBox.Api/wwwroot → www, then cap sync (iOS + Android)
```

## iPhone (Mac)
First time on this copy:
```bash
cd mobile
npm install
npm run ios         # sync + open Xcode
```
In Xcode:
1. Click **App** (blue icon) → **TARGETS: App** → **Signing & Capabilities**.
2. Tick *Automatically manage signing*, then pick your **Personal Team**. The bundle identifier is already `np.prajwal.billbox`.
3. Select your iPhone at the top and press **▶**.

The camera, photo library, local network and plain-HTTP permissions are already in `ios/App/App/Info.plist`.
On first launch, allow **Local Network**. Allow **Notifications** when you make your first payment.
Free signing expires after 7 days; press ▶ again to reinstall.

## Android (Windows / Mac)
```bash
cd mobile
npm install
npm run android     # sync + open Android Studio
```
Then pick a device and press **Run ▶**. For the emulator, set `www/config.js` to `http://10.0.2.2:5080` first (or change it in the app).

## Payment modes (server profiles)
| Profile | What "Pay with eSewa" does |
|---|---|
| `phone` | Test mode: an approve screen inside BillBox, no eSewa |
| `phone-mock` | The full eSewa round trip with a local stand-in checkout page (in-app browser → callback → back to the app) |
| `phone-sandbox` | eSewa's real test environment (eSewa ID 9806800001–5, password Nepal@123, token 123456) |

Each partner shop's eSewa merchant code and secret go in `Prize:Merchants` in `appsettings.json`. Until you have the real ones they're set to eSewa's test merchant (`EPAYTEST`).

## Start the server
In the top `BillBox` folder:
```bash
dotnet run --project src/BillBox.Api --launch-profile phone
```
Sign in with any Nepali mobile number (98/97/96…). In development the 6-digit code shows on screen and in the server log; no SMS is sent.

## Notes
- `npm run ios` / `npm run android` copy the web app into the native projects first (`www/`, `ios/App/App/public`, `android/.../assets/public` are generated, so they're not in the zip).
- **IRD registration** opens prize.ird.gov.np inside the app. BillBox matches the form fields by their labels, fills them in (green outline), and shows a panel with every value to copy if a field didn't fill. You check the fields and tap IRD's own button; when the coupon number appears, BillBox saves it and closes the page. IRD's site couldn't be inspected from where this was built, so the field matching was tested on look-alike forms. Check it on the real site first.
- **Production:** serve the API over HTTPS, remove `NSAllowsArbitraryLoads` and `cleartext`, and send OTPs through a real SMS gateway (implement `ISmsSender`).
