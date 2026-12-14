// The only thing the BillBox page can ask the Mac app to do: open IRD with a fill-in script and wait for the coupon.
const { contextBridge, ipcRenderer } = require('electron');
contextBridge.exposeInMainWorld('billboxDesktop', {
  irdAssist: code => ipcRenderer.invoke('ird-assist', String(code)),
});
