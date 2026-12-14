import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { server, token } from '../lib/api';
import ZoomImage from './ZoomImage';
import type { EntryStatus, PayMethod } from '../lib/types';

// ---------- toast ----------
const ToastCtx = createContext<(msg: string) => void>(() => {});
export const useToast = () => useContext(ToastCtx);
export function ToastProvider({ children }: { children: ReactNode }) {
  const [msg, setMsg] = useState('');
  useEffect(() => { if (!msg) return; const t = setTimeout(() => setMsg(''), 3200); return () => clearTimeout(t); }, [msg]);
  return (
    <ToastCtx.Provider value={setMsg}>
      {children}
      <div role="status" aria-live="polite"
        className={`pointer-events-none fixed inset-x-4 bottom-[calc(84px+env(safe-area-inset-bottom))] z-50 mx-auto max-w-md lg:inset-x-auto lg:bottom-8 lg:right-8 lg:w-96 rounded-xl bg-ink px-4 py-3 text-center text-sm font-semibold text-paper shadow-lg transition-opacity ${msg ? 'opacity-100' : 'opacity-0'}`}>
        {msg}
      </div>
    </ToastCtx.Provider>
  );
}

// ---------- small pieces ----------
export const rs = (n: number) => 'Rs ' + n.toLocaleString('en-IN', { minimumFractionDigits: n % 1 ? 2 : 0, maximumFractionDigits: 2 });

export const METHOD_LABEL: Record<PayMethod, string> = { cash: 'Cash', card: 'Card', qr: 'QR', wallet: 'Wallet', esewa: 'eSewa', other: 'Other' };

const STATUS: Record<EntryStatus, [string, string]> = {
  NeedsRegistration: ['Enrol on IRD', 'bg-warnbg text-warn'],
  Entered: ['In the draw', 'bg-okbg text-ok'],
  Won: ['Won', 'bg-acc text-white'],
  Claimed: ['Claimed', 'bg-okbg text-ok'],
  NotEligible: ['Not eligible', 'bg-line text-mut'],
};
export const StatusPill = ({ s }: { s: EntryStatus }) => <span className={`pill ${STATUS[s][1]}`}>{STATUS[s][0]}</span>;

export function Header({ title, back, right }: { title: string; back?: () => void; right?: ReactNode }) {
  return (
    <header className="sticky top-0 z-10 flex min-w-0 items-center gap-2 bg-paper/95 px-4 pb-3 pt-[calc(12px+env(safe-area-inset-top))] backdrop-blur lg:pb-5 lg:pt-8">
      {back && <button onClick={back} aria-label="Back" className="-ml-2 grid size-10 shrink-0 place-items-center rounded-full text-2xl">‹</button>}
      <h1 className="min-w-0 flex-1 truncate text-xl font-extrabold tracking-tight lg:text-3xl">{title}</h1>
      {right && <div className="shrink-0">{right}</div>}
    </header>
  );
}

export function Field({ label, children, hint }: { label: string; children: ReactNode; hint?: ReactNode }) {
  return <label className="block min-w-0"><span className="field-label">{label}</span>{children}{hint && <span className="mt-1 block text-xs text-mut">{hint}</span>}</label>;
}

/** Shows a copyable value: tap to copy. */
export function CopyRow({ label, value }: { label: string; value?: string | number | null }) {
  const toast = useToast();
  if (value == null || value === '') return null;
  return (
    <button type="button" className="flex w-full items-center justify-between gap-3 border-b border-line py-2.5 text-left last:border-0"
      onClick={() => navigator.clipboard?.writeText(String(value)).then(() => toast(`${label} copied`), () => {})}>
      <span className="shrink-0 text-sm text-mut">{label}</span><span className="mono min-w-0 break-all text-right font-semibold">{value}</span>
    </button>
  );
}

/** Receipt photos need the bearer token, so fetch them as a blob. */
/** Object URL of a saved bill's photo (fetched with the sign-in token). */
export function useReceiptImage(id?: string | null) {
  return useQuery({ queryKey: ['receipt-img', id], staleTime: Infinity, enabled: !!id, queryFn: async () => URL.createObjectURL(await fetchBlob(id!)) }).data;
}

export function ReceiptImage({ id, className, zoom }: { id: string; className?: string; zoom?: boolean }) {
  const { data } = useQuery({
    queryKey: ['receipt-img', id], staleTime: Infinity,
    queryFn: async () => URL.createObjectURL(await fetchBlob(id)),
  });
  if (!data) return <div className={`min-h-40 animate-pulse rounded-2xl bg-line ${className ?? ''}`} />;
  return zoom ? <ZoomImage src={data} alt="Bill photo" className={className} /> : <img src={data} alt="Bill photo" className={className} />;
}
async function fetchBlob(id: string): Promise<Blob> {
  const r = await fetch(`${server()}/api/receipts/${id}/image`, { headers: { Authorization: `Bearer ${token()}` } });
  if (!r.ok) throw new Error('image');
  return r.blob();
}

export function useOnline() {
  const [online, setOnline] = useState(navigator.onLine);
  const up = useCallback(() => setOnline(true), []), down = useCallback(() => setOnline(false), []);
  useEffect(() => { addEventListener('online', up); addEventListener('offline', down); return () => { removeEventListener('online', up); removeEventListener('offline', down); }; }, [up, down]);
  return [online, setOnline] as const;
}

/** "Draw on 7 Dec" / "Draw around 16 Aug (already held: check IRD's winner list)". */
export function drawText(e: { drawDate: string; drawDateApproximate: boolean }) {
  const today = new Date(Date.now() + 5.75 * 3600000).toISOString().slice(0, 10);
  const when = `${e.drawDateApproximate ? 'around' : 'on'} ${e.drawDate}`;
  return e.drawDate < today ? `Draw was ${when} (already held: check IRD's winner list)` : `Draw ${when}`;
}
export const drawPassed = (e: { drawDate: string }) => e.drawDate < new Date(Date.now() + 5.75 * 3600000).toISOString().slice(0, 10);
