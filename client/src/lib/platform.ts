import { Capacitor } from '@capacitor/core';

/** True inside the iOS/Android app (Capacitor), false in a browser. */
export const NATIVE = Capacitor.isNativePlatform();

/** True inside the BillBox Mac app (desktop/), which can open IRD in its own window. */
export const DESKTOP = typeof window !== 'undefined' && !!(window as { billboxDesktop?: unknown }).billboxDesktop;

/** True when the "BillBox helper for IRD" browser extension (extension/) is installed in this browser. */
export const hasIrdHelper = () => typeof document !== 'undefined' && document.documentElement.dataset.billboxExt === '1';

declare global {
  interface Window {
    BILLBOX_SERVER?: string;
    billboxDesktop?: { irdAssist(code: string): Promise<string> };
    cordova?: { InAppBrowser?: { open(url: string, target: string, options: string): InAppBrowserRef } };
  }
}
export interface InAppBrowserRef {
  addEventListener(ev: 'loadstop' | 'exit' | 'loaderror', cb: () => void): void;
  executeScript(d: { code: string }, cb?: (result: unknown[]) => void): void;
  close(): void;
}

/** Cordova plugins (the IRD in-app browser) are ready after 'deviceready'. */
export function cordovaReady(): Promise<boolean> {
  if (!NATIVE) return Promise.resolve(false);
  if (window.cordova?.InAppBrowser) return Promise.resolve(true);
  return new Promise(resolve => {
    const done = () => resolve(!!window.cordova?.InAppBrowser);
    document.addEventListener('deviceready', done, { once: true });
    if (!window.cordova) { const s = document.createElement('script'); s.src = 'cordova.js'; s.onerror = done; document.head.appendChild(s); }
    setTimeout(done, 3000);
  });
}
