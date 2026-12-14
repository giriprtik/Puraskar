# BillBox for Mac

The BillBox app in its own Mac window. Unlike the browser, it can enrol cash bills on IRD for you:
IRD opens in a BillBox window, the bill details are filled in, you do IRD's security check and tap
**Generate prize coupon**, and the coupon is saved to the bill.

```bash
# 1. the server (one Terminal window)
cd ../src/BillBox.Api && dotnet run --launch-profile phone

# 2. the Mac app (another Terminal window)
cd desktop
npm install          # first time only (downloads Electron, ~100 MB)
npm start
```

Server elsewhere? `BILLBOX_URL=http://192.168.1.185:5080 npm start`

Make a double-clickable app: `npm run pack` → `dist/mac-arm64/BillBox.app` (drag it to Applications).
It's unsigned, so the first time: right-click it → **Open** → **Open**.
