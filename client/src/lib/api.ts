import { store } from './store';

export class OfflineError extends Error { constructor() { super('You are offline or the BillBox server can\'t be reached.'); } }
export class AuthError extends Error {}

export const server = () => (store.get('bb-server') ?? window.BILLBOX_SERVER ?? '').replace(/\/+$/, '');
export const token = () => store.get('bb-token');
export const absolute = (path: string) => new URL(server() + path, location.href).href;

let offlineListener: ((v: boolean) => void) | null = null;
export const onOfflineChange = (cb: (v: boolean) => void) => { offlineListener = cb; };

export async function api<T = unknown>(path: string, opts: RequestInit = {}): Promise<T> {
  const headers = new Headers(opts.headers);
  const t = token();
  if (t) headers.set('Authorization', 'Bearer ' + t);
  let res: Response;
  try { res = await fetch(server() + path, { ...opts, headers, signal: opts.signal ?? AbortSignal.timeout(20000) }); }
  catch { offlineListener?.(true); throw new OfflineError(); }
  offlineListener?.(false);
  if (res.status === 401 && !path.startsWith('/api/auth/')) { signOutLocal(); throw new AuthError('Please sign in again.'); }
  if (res.status === 204) return null as T;
  const body = res.headers.get('content-type')?.includes('json') ? await res.json() : null;
  if (!res.ok) {
    const msg = body?.errors ? Object.values(body.errors as Record<string, string[]>).flat().join(' ') : body?.error || `Request failed (${res.status})`;
    throw new Error(msg);
  }
  return body as T;
}

export const post = <T = unknown>(path: string, data?: unknown, method = 'POST') =>
  api<T>(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data ?? {}) });

/** GET that falls back to the last saved copy when offline: the offline bill vault. */
export async function cached<T>(path: string): Promise<T> {
  const key = 'bb-cache:' + (store.json<{ id: string }>('bb-user')?.id ?? '') + path;
  try { const data = await api<T>(path); store.set(key, JSON.stringify(data)); return data; }
  catch (e) {
    if (!(e instanceof OfflineError)) throw e;
    const saved = store.json<T>(key);
    if (saved) return saved;
    throw e;
  }
}

export function signOutLocal() {
  store.set('bb-token', null); store.set('bb-user', null);
  try { Object.keys(localStorage).filter(k => k.startsWith('bb-cache:')).forEach(k => localStorage.removeItem(k)); } catch { /* ignore */ }
  window.dispatchEvent(new Event('bb-auth'));
}
