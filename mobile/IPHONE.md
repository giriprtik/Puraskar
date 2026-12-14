# Put BillBox on your iPhone

The iOS project in `ios/` is already built from the latest app and synced: the web build is in `ios/App/App/public`,
plugins (camera, notifications, in-app browser, deep links) are wired in `Package.swift`. You only sign and run it.

1. **Start the server on your Mac** (the app talks to it over Wi-Fi):
   ```bash
   cd BillBox/src/BillBox.Api
   dotnet run --launch-profile phone        # test gateway
   # or: dotnet run --launch-profile phone-mock   (fake eSewa page)
   ```
   Your Mac's IP must match `www/config.js` (`http://192.168.1.185:5080`). If it changed, edit it in the app: Profile → Server.
2. **Open the project:** double-click `mobile/ios/App/App.xcodeproj` (or `cd mobile && npm run open:ios`).
3. **Signing (once):** click **App** (blue icon, left) → target **App** → **Signing & Capabilities** → Team: your Apple ID.
4. **Pick your iPhone** in the device menu at the top, plug it in (or same Wi-Fi), press **▶ Run**.
5. First run only: on the iPhone, Settings → General → VPN & Device Management → trust your Apple ID.
   Allow **Local Network**, **Camera** and **Notifications** when asked.

A free Apple ID install lasts 7 days; press Run again to renew.

After changing code: `cd mobile && npm run sync:ios` (builds `../client`, copies it, syncs iOS; needs Node 24+), then Run in Xcode.
First time on a new machine: `npm run setup`.
