/** Bill reminders: native local notifications in the app; in the browser the server is polled for due reminders. */
import { LocalNotifications } from '@capacitor/local-notifications';
import { api } from './api';
import { NATIVE } from './platform';
import { store } from './store';
import type { DueReminder } from './types';

const rs = (n: number) => 'Rs ' + n.toLocaleString('en-IN');
export function reminderText(r: { sequence: number; merchant: string; amount: number }) {
  const title = r.sequence <= 1 ? `Get your bill from ${r.merchant}` : r.sequence === 2 ? `Still need the bill from ${r.merchant}` : `Last reminder: bill from ${r.merchant}`;
  return { title, body: `Ask for the VAT/PAN bill for ${rs(r.amount)}, then tap to scan it.` };
}

export async function askNotify() {
  try {
    if (NATIVE) await LocalNotifications.requestPermissions();
    else if ('Notification' in window && Notification.permission === 'default') await Notification.requestPermission();
  } catch { /* can be enabled later in Settings */ }
}

/** Numeric, stable notification id from a reminder id. */
const nid = (s: string) => { let h = 0; for (const c of s) h = (h * 31 + c.charCodeAt(0)) | 0; return Math.abs(h) % 2147483647; };

/** Schedules the payment's bill reminders on the phone, once per payment. */
export async function scheduleReminders(paymentId: string) {
  if (!NATIVE) return;
  const done = store.json<string[]>('bb-scheduled') ?? [];
  if (done.includes(paymentId)) return;
  try {
    const list = await api<{ id: string; sequence: number; dueAt: string; merchant: string; amount: number }[]>(`/api/payments/${encodeURIComponent(paymentId)}/reminders`);
    const soon = Date.now() + 2000;
    const notifications = list.map(r => ({
      id: nid(r.id), ...reminderText(r), extra: { paymentId },
      schedule: { at: new Date(Math.max(Date.parse(r.dueAt), soon)), allowWhileIdle: true },
    }));
    if (notifications.length) await LocalNotifications.schedule({ notifications });
    store.set('bb-scheduled', JSON.stringify([...done, paymentId].slice(-200)));
  } catch { /* best effort */ }
}

export async function cancelReminders(paymentId?: string) {
  if (!NATIVE) return;
  try {
    const { notifications } = await LocalNotifications.getPending();
    const mine = notifications.filter(n => !paymentId || n.extra?.paymentId === paymentId).map(n => ({ id: n.id }));
    if (mine.length) await LocalNotifications.cancel({ notifications: mine });
  } catch { /* ignore */ }
}

/** Browser only: reminders that are due now (the server tracks them). */
export async function dueReminders(): Promise<DueReminder[]> {
  if (NATIVE) return [];
  try { return await api<DueReminder[]>('/api/reminders/due'); } catch { return []; }
}
