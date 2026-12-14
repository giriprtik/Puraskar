/**
 * iPhone document camera (Apple VisionKit, registered natively as "DocScan" in mobile/ios/App/App/CapacitorView.swift).
 * It shows its own guidance ("Move closer", "Hold still"), finds the bill's edges, captures automatically and
 * straightens the page. Elsewhere (browser, Android) the app uses its own live scanner.
 */
import { registerPlugin } from '@capacitor/core';
import { NATIVE } from './platform';

interface DocScanPlugin {
  isAvailable(): Promise<{ available: boolean }>;
  scan(): Promise<{ base64?: string; cancelled?: boolean; pages?: number }>;
}
const DocScan = registerPlugin<DocScanPlugin>('DocScan');

let available: Promise<boolean> | null = null;
export const docScanAvailable = () =>
  (available ??= NATIVE ? DocScan.isAvailable().then(r => r.available).catch(() => false) : Promise.resolve(false));

/** The scanned bill as a JPEG, or null if the user cancelled. */
export async function scanDocument(): Promise<Blob | null> {
  const r = await DocScan.scan();
  if (r.cancelled || !r.base64) return null;
  const bin = atob(r.base64), bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return new Blob([bytes], { type: 'image/jpeg' });
}
