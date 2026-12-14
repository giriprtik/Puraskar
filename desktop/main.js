// BillBox for Mac. Loads the BillBox web app from your server in its own window, and does IRD enrolment the same way
// the phone app does: IRD's own site opens in a BillBox window, the form is filled with the bill's details, YOU
// complete IRD's security check and tap "Generate prize coupon", and the 12-digit coupon is read off the page and
// saved. Nothing here bypasses a CAPTCHA, OTP or rate limit.
const { app, BrowserWindow, ipcMain, shell } = require('electron');
const path = require('path');

// Where the BillBox server runs. Override with: BILLBOX_URL=http://192.168.1.185:5080 npm start
const APP_URL = process.env.BILLBOX_URL || 'http://localhost:5080';
const IRD_URL = 'https://prize.ird.gov.np/';
let main;

function createMain() {
  main = new BrowserWindow({
    width: 460, height: 900, minWidth: 360, minHeight: 600, title: 'BillBox',
    backgroundColor: '#f2ede5',
    webPreferences: { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, nodeIntegration: false, sandbox: true },
  });
  main.loadURL(APP_URL).catch(() => {
    main.loadURL('data:text/html;charset=utf-8,' + encodeURIComponent(
      `<body style="font:16px system-ui;padding:32px;background:#f2ede5">
       <h2>BillBox server isn't running</h2>
       <p>Start it in Terminal, then reopen BillBox:</p>
       <pre style="background:#fff;padding:12px;border-radius:8px">cd ~/Desktop/BillBox5/src/BillBox.Api
dotnet run --launch-profile phone</pre><p>Looking for: ${APP_URL}</p></body>`));
  });
  // Links that open a new window (IRD in the browser fallback, help pages) go to your normal browser.
  main.webContents.setWindowOpenHandler(({ url }) => { shell.openExternal(url); return { action: 'deny' }; });
}

/**
 * Opens IRD in a BillBox window, runs the fill-in script after every page load, and polls for the coupon.
 * Resolves with the coupon, or '' if the user closed the window first.
 */
ipcMain.handle('ird-assist', (_e, code) => new Promise(resolve => {
  const win = new BrowserWindow({
    parent: main, width: 980, height: 900, title: 'IRD prize form · filled by BillBox',
    webPreferences: { contextIsolation: true, nodeIntegration: false, sandbox: true },
  });
  let done = false;
  const finish = c => { if (done) return; done = true; clearInterval(poll); resolve(c); };
  win.webContents.on('did-finish-load', () => win.webContents.executeJavaScript(code).catch(() => {}));
  win.webContents.setWindowOpenHandler(({ url }) => { shell.openExternal(url); return { action: 'deny' }; });
  const poll = setInterval(async () => {
    if (win.isDestroyed()) return;
    const c = await win.webContents.executeJavaScript('(window.__bb && window.__bb.coupon) || ""').catch(() => '');
    if (typeof c === 'string' && /^\d{12}$/.test(c)) {
      await win.webContents.executeJavaScript(
        `window.__bb && window.__bb.status && window.__bb.status("Saved in BillBox ✓ Coupon ${c}. Closing…")`).catch(() => {});
      finish(c);
      setTimeout(() => { if (!win.isDestroyed()) win.close(); main?.focus(); }, 2500);
    }
  }, 1500);
  win.on('closed', () => finish(''));
  win.loadURL(IRD_URL);
}));

app.whenReady().then(createMain);
app.on('window-all-closed', () => app.quit());
app.on('activate', () => { if (BrowserWindow.getAllWindows().length === 0) createMain(); });
