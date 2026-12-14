import { useEffect, useMemo, useRef, useState } from 'react';
import { post } from '../lib/api';
import { adToBs, bsToAd, normBs } from '../lib/bsdate';
import { checkEligibility, crossCheck, fiscalYear } from '../lib/parse';
import { DOC_TYPES, normalizeReceipt, shopName, toBillFields, type FullReceipt, type Issue, type ScanStatus } from '../lib/receipt';
import type { PayMethod } from '../lib/types';
import PhotoViewer from './PhotoViewer';
import ReceiptCard from './ReceiptCard';

export interface ReviewSave { receipt: FullReceipt; kept: boolean; fingerprint: string | null; edited: string[] }
export interface ReviewProps {
  image: string;
  receipt: FullReceipt;
  status?: ScanStatus | null; templateName?: string | null; issues?: Issue[]; fingerprint?: string | null;
  /** Where the fields came from, for the header line. */
  source: string;
  /** The server's reader is available: edits are re-checked there. */
  revalidate: boolean;
  /** Paid in BillBox: shop and payment type come from the payment. */
  paid?: { merchant: string; amount: number } | null;
  saveLabel: string; busy: boolean; error?: string;
  extraActions?: React.ReactNode;
  onSave: (s: ReviewSave) => void;
}

const today = () => new Date(Date.now() + 5.75 * 3600000).toISOString().slice(0, 10);
const FIELD_OF: Record<string, string> = { billNo: 'billNumber', pan: 'seller.pan', panvat: 'seller.pan', date: 'date', amount: 'total', amountRead: 'total', total: 'total', items: 'lineItems', lines: 'lineItems', vat: 'vat' };
const BOX_OF = (f?: string | null) => (f === 'dateBs' || f === 'dateAd' ? 'date' : f ?? '');
const SEV_STYLE = { Error: 'border-[#f1cdc9] bg-[#fbe9e7]', Warning: 'border-[#f3dcb5] bg-[#fdf2df]', Info: 'border-line bg-paper' } as const;
const SEV_ICON = { Error: 'bg-[#b3261e]', Warning: 'bg-[#a45f00]', Info: 'bg-mut' } as const;
const BLOCKING = /DUPLICATE|NOT_A_RECEIPT|NOT_RECEIPT|ILLEGIBLE/i;

/** Number input that keeps what you type ("12.") and reports a number (or null). */
function NumInput({ value, onChange, className, ...rest }: { value?: number | null; onChange: (v: number | null) => void } & Omit<React.InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange'>) {
  const [s, setS] = useState(value == null ? '' : String(value));
  const last = useRef(value);
  useEffect(() => { if (value !== last.current) { setS(value == null ? '' : String(value)); last.current = value; } }, [value]);
  return <input {...rest} inputMode="decimal" className={className} value={s} onChange={e => {
    const t = e.target.value.replace(/[^\d.\-]/g, ''); setS(t);
    const n = t === '' || t === '-' ? null : Number(t); const v = n == null || isNaN(n) ? null : n; last.current = v; onChange(v);
  }} />;
}

/**
 * Review a bill side by side with its photo (Receipt Digitizer layout): every field, grouped into shop, bill,
 * items, totals and other fields; problems listed with a "Show" link to the spot on the photo; a digital copy;
 * save pinned at the bottom. Dates: typing the BS date fills the AD date and the other way round (exact calendar).
 */
export default function ReceiptReview(p: ReviewProps) {
  const [r, setR] = useState<FullReceipt>(() => normalizeReceipt(p.receipt));
  const [edited, setEdited] = useState<Set<string>>(new Set());
  const [server, setServer] = useState({ status: p.status ?? null, template: p.templateName ?? null, issues: p.issues ?? [], fingerprint: p.fingerprint ?? null });
  const [pane, setPane] = useState<'fields' | 'card'>('fields');
  const [focus, setFocus] = useState<{ key: string; n: number } | null>(null);
  const [warnOk, setWarnOk] = useState(false);
  const [kept, setKept] = useState(true);
  const first = useRef(true);

  const touch = (path: string) => { setEdited(e => new Set(e).add(path)); setWarnOk(false); };
  const set = (path: string, v: unknown) => {
    touch(path);
    setR(old => {
      const n: FullReceipt = { ...old, seller: { ...old.seller } };
      if (path.startsWith('seller.')) (n.seller as Record<string, unknown>)[path.slice(7)] = v;
      else (n as unknown as Record<string, unknown>)[path] = v;
      if (path === 'dateBs') { const ad = bsToAd(String(v ?? '')); if (ad) n.dateAd = ad; }
      if (path === 'dateAd') { const bs = adToBs(String(v ?? '')); if (bs) n.dateBs = bs; }
      return n;
    });
  };
  const setItem = (i: number, k: string, v: unknown) => { touch('lineItems'); setR(o => ({ ...o, lineItems: o.lineItems.map((it, j) => (j === i ? { ...it, [k]: v } : it)) })); };

  // Re-check edits on the server (status, problems, fingerprint), like the Receipt Digitizer does.
  useEffect(() => {
    if (first.current) { first.current = false; return; }
    if (!p.revalidate) return;
    const t = setTimeout(() => {
      post<{ status: ScanStatus; templateName: string; issues: Issue[]; fingerprint?: string | null }>('/api/scan/revalidate', { receipt: r, editedFields: [...edited] })
        .then(v => setServer({ status: v.status, template: v.templateName, issues: v.issues ?? [], fingerprint: v.fingerprint ?? null })).catch(() => { /* keep the last result */ });
    }, 700);
    return () => clearTimeout(t);
  }, [r, edited, p.revalidate]);

  const fields = useMemo(() => toBillFields(r), [r]);
  // A duplicate found when the bill was read stays flagged while PAN, bill no. and date are unchanged
  // (re-checking edits doesn't look for duplicates again).
  const key = (x: FullReceipt) => `${(x.seller.pan ?? '').replace(/\D/g, '')}|${(x.billNumber ?? '').trim().toLowerCase()}|${x.dateAd ?? ''}`;
  const [firstKey] = useState(() => key(normalizeReceipt(p.receipt)));
  const sticky = useMemo(() => (key(r) === firstKey ? (p.issues ?? []).filter(i => BLOCKING.test(i.code)) : []), [r, firstKey, p.issues]);
  const local = useMemo(() => crossCheck(fields, new Date(today() + 'T12:00:00')), [fields]);
  const elig = useMemo(() => checkEligibility({ pan: fields.pan, amount: fields.amount, method: r.paymentMethod ?? undefined, shop: shopName(r), text: r.transcription ?? '' }), [fields, r]);

  // One list of problems: ours (IRD fields, PAN/VAT, arithmetic) and the reader's (template checks, duplicates, overwritten values).
  const issues: Issue[] = useMemo(() => {
    const out: Issue[] = local.filter(c => c.state !== 'ok').map(c => ({ code: c.id, field: FIELD_OF[c.id] ?? null, severity: c.state === 'fail' ? 'Error' : 'Warning', message: c.label }));
    elig.problems.forEach(m => out.push({ code: 'ELIGIBILITY', field: null, severity: 'Error', message: m }));
    const seen = new Set(out.map(i => i.message));
    [...sticky, ...server.issues].forEach(i => { if (!seen.has(i.message) && i.code !== 'MANUALLY_EDITED') { seen.add(i.message); out.push(i); } });
    return out;
  }, [local, elig, server.issues, sticky]);
  const blocking = issues.filter(i => i.severity === 'Error' && (local.some(c => c.state === 'fail' && c.id === i.code) || i.code === 'ELIGIBILITY' || BLOCKING.test(i.code)));
  const needsTick = issues.some(i => !blocking.includes(i) && i.severity !== 'Info');
  const canSave = !blocking.length && (!needsTick || warnOk) && !p.busy;
  const status: ScanStatus = blocking.length ? 'Rejected' : issues.some(i => i.severity !== 'Info') || edited.size ? 'NeedsReview' : (server.status ?? 'NeedsReview');
  const okChecks = local.filter(c => c.state === 'ok');
  const conf = (k: string) => r.fieldConfidence?.[k];

  const lab = 'mb-1 block text-[12px] font-medium text-mut';
  const inp = 'block min-h-10 w-full min-w-0 rounded-[7px] border border-line bg-white px-2.5 text-[14px] outline-none focus:border-[#2a4a3b] focus:ring-2 focus:ring-[#2a4a3b]/20';
  const group = 'border-t border-line pt-4 first:border-0 first:pt-0';
  const h3 = 'mb-3 text-[13px] font-semibold uppercase tracking-wide text-mut';
  const fieldIssues = (f: string) => issues.filter(i => i.severity !== 'Info' && (i.field === f || (f === 'date' && (i.field === 'dateBs' || i.field === 'dateAd'))));
  const Under = ({ f }: { f: string }) => <>{fieldIssues(f).map((i, n) => <p key={n} className={`mt-1 text-[11px] ${i.severity === 'Error' ? 'text-[#b3261e]' : 'text-[#a45f00]'}`}>{i.message}</p>)}</>;
  const Low = ({ k }: { k: string }) => { const c = conf(k); return c != null && c < 0.85 ? <span className="ml-1 rounded bg-[#fdf2df] px-1 text-[10px] font-semibold text-[#a45f00]" title="The reader wasn't sure">{Math.round(c * 100)}%</span> : null; };
  const showBox = (f?: string | null) => { const k = BOX_OF(f); if (r.fieldBoxes?.[k]) setFocus({ key: k, n: Date.now() }); };

  return (
    <div className="lg:grid lg:h-[calc(100dvh-8.5rem)] lg:grid-cols-[minmax(0,1fr)_minmax(420px,520px)] lg:overflow-hidden lg:rounded-2xl lg:border lg:border-line">
      <div className="sticky top-0 z-[5] h-[42vh] lg:static lg:h-auto lg:min-h-0">
        <PhotoViewer src={p.image} boxes={r.fieldBoxes} focus={focus} title={p.source} />
      </div>

      <section className="flex min-h-0 flex-col border-line bg-white text-[#1d1a16] [color-scheme:light] lg:border-l" aria-label="What was read from the bill"
        style={{ ['--color-ink' as string]: '#1d1a16', ['--color-mut' as string]: '#6b645a', ['--color-line' as string]: '#e2dbcf', ['--color-paper' as string]: '#f2ede5' }}>
        <div className="grid flex-none gap-2.5 border-b border-line px-4 pt-3 lg:px-5">
          <div className="flex min-w-0 items-center gap-2.5">
            <span className={`whitespace-nowrap rounded-full px-2.5 py-0.5 text-[11px] font-semibold ${status === 'Verified' ? 'bg-[#e4f3ea] text-[#1f7a4d]' : status === 'Rejected' ? 'bg-[#fbe9e7] text-[#b3261e]' : 'bg-[#fdf2df] text-[#a45f00]'}`}>
              {status === 'NeedsReview' ? 'Needs review' : status}</span>
            <span className="min-w-0 truncate text-[13px] text-mut">{server.template ? `${server.template} · ` : ''}{p.source}</span>
          </div>
          <div className="flex gap-5" role="tablist">
            {(['fields', 'card'] as const).map(t => (
              <button key={t} type="button" role="tab" aria-selected={pane === t} onClick={() => setPane(t)}
                className={`-mb-px border-b-2 pb-2.5 pt-1 text-[13px] font-medium ${pane === t ? 'border-ink text-ink' : 'border-transparent text-mut'}`}>{t === 'fields' ? 'Fields' : 'Digital receipt'}</button>
            ))}
          </div>
        </div>

        <div className="min-h-0 flex-1 overflow-auto px-4 py-4 lg:px-5" style={{ fontFamily: '"NepDigits", "Poppins", system-ui, sans-serif' }}>
          {pane === 'card' ? <ReceiptCard r={r} status={status} edited={[...edited]} /> : (
            <div className="space-y-4">
              {issues.length > 0 && (
                <ul className="grid gap-1.5" aria-live="polite">
                  {issues.map((i, n) => (
                    <li key={n} className={`flex items-start gap-2.5 rounded-[7px] border px-2.5 py-2 text-[12px] leading-snug ${SEV_STYLE[i.severity]}`}>
                      <span className={`mt-0.5 grid size-4 flex-none place-items-center rounded-full text-[10px] font-bold text-white ${SEV_ICON[i.severity]}`} aria-hidden>{i.severity === 'Info' ? 'i' : '!'}</span>
                      <span className="min-w-0 flex-1">{i.message}</span>
                      {r.fieldBoxes?.[BOX_OF(i.field)] && <button type="button" className="font-semibold underline" onClick={() => showBox(i.field)}>Show</button>}
                    </li>
                  ))}
                </ul>
              )}
              {okChecks.length > 0 && <p className="text-[12px] text-[#1f7a4d]">✓ {okChecks.map(c => c.label.replace(/\.$/, '')).join(' · ')}</p>}
              {r.transcription && (
                <details className="rounded-[7px] border border-line bg-paper/50 px-3 py-2 text-[12px]">
                  <summary className="cursor-pointer font-medium text-mut">Text read on the bill</summary>
                  <pre className="mt-2 max-h-60 overflow-auto whitespace-pre-wrap font-mono text-[11px]">{r.transcription}</pre>
                </details>
              )}

              <section className={group}>
                <h3 className={h3}>Shop</h3>
                <div className="grid grid-cols-2 gap-3">
                  <label className="col-span-2"><span className={lab}>Name (Nepali)</span><input className={inp} value={r.seller.nameNative ?? ''} onChange={e => set('seller.nameNative', e.target.value)} disabled={!!p.paid} /></label>
                  <label className="col-span-2"><span className={lab}>Name (English)<Low k="seller.name" /></span><input className={inp} value={r.seller.name ?? ''} onChange={e => set('seller.name', e.target.value)} disabled={!!p.paid} /></label>
                  <label className="col-span-2"><span className={lab}>Address</span><input className={inp} value={r.seller.address ?? ''} onChange={e => set('seller.address', e.target.value)} /></label>
                  <label className="col-span-2 min-[420px]:col-span-1"><span className={lab}>PAN / VAT no.<Low k="seller.pan" /></span>
                    <input className={inp + ' font-mono'} inputMode="numeric" maxLength={9} value={r.seller.pan ?? ''} onFocus={() => showBox('seller.pan')} onChange={e => set('seller.pan', e.target.value.replace(/\D/g, ''))} />
                    <span className="mt-1 block text-[11px] text-mut">PAN and VAT no. are the same 9 digits. The seller's, not yours.</span><Under f="seller.pan" /></label>
                  <label className="col-span-2 min-[420px]:col-span-1"><span className={lab}>Phones</span>
                    <input className={inp} value={r.seller.phones.join(', ')} onChange={e => set('seller.phones', e.target.value.split(/[,;]\s*/).filter(Boolean))} /></label>
                </div>
                {r.panPrinted && r.vatPrinted && r.panPrinted !== r.vatPrinted && (
                  <div className="mt-2 rounded-[7px] bg-[#fdf2df] p-2.5 text-[12px] text-[#a45f00]">The bill shows two numbers. Which is the seller's?
                    <div className="mt-1.5 flex gap-2">{[r.panPrinted, r.vatPrinted].map(n => <button type="button" key={n} className={`rounded border px-2 py-1 font-mono ${r.seller.pan === n ? 'border-[#1f7a4d] bg-[#e4f3ea] text-[#1f7a4d]' : 'border-line bg-white text-ink'}`}
                      onClick={() => { set('seller.pan', n); setR(o => ({ ...o, panPrinted: n, vatPrinted: n })); }}>{n}</button>)}</div></div>
                )}
              </section>

              <section className={group}>
                <h3 className={h3}>Bill</h3>
                <div className="grid grid-cols-2 gap-3">
                  <label><span className={lab}>Bill no.<Low k="billNumber" /></span><input className={inp + ' font-mono'} value={r.billNumber ?? ''} onFocus={() => showBox('billNumber')} onChange={e => set('billNumber', e.target.value)} /><Under f="billNumber" /></label>
                  <label><span className={lab}>Type</span>
                    <select className={inp} value={r.documentType ?? ''} onChange={e => set('documentType', e.target.value || null)}>
                      <option value="">—</option>{DOC_TYPES.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select></label>
                  <label><span className={lab}>Date (BS)<Low k="date" /></span>
                    <input className={inp + ' font-mono'} placeholder="YYYY/MM/DD" value={r.dateBs ?? ''} onFocus={() => showBox('date')}
                      onChange={e => set('dateBs', e.target.value)} onBlur={e => e.target.value && set('dateBs', normBs(e.target.value))} /></label>
                  <label><span className={lab}>Date (AD)</span>
                    <input type="date" className={inp} max={today()} value={r.dateAd ?? ''} onFocus={() => showBox('date')} onChange={e => set('dateAd', e.target.value || null)} /></label>
                  <p className="col-span-2 -mt-1 text-[11px] text-mut">{r.dateAd ? `Fiscal year ${fiscalYear(r.dateAd)} · ` : ''}Typing one date fills in the other.</p>
                  <div className="col-span-2"><Under f="date" /></div>
                  {!p.paid && <label><span className={lab}>Paid by</span>
                    <select className={inp} value={r.paymentMethod ?? 'cash'} onChange={e => set('paymentMethod', e.target.value as PayMethod)}>
                      <option value="cash">Cash</option><option value="card">Card</option><option value="qr">QR (Fonepay/NepalPay)</option><option value="wallet">Wallet app</option><option value="other">Other</option></select></label>}
                  <label><span className={lab}>Warranty (months)</span><NumInput className={inp} value={r.warrantyMonths} onChange={v => set('warrantyMonths', v)} /></label>
                </div>
              </section>

              <section className={group}>
                <div className="mb-3 flex items-center justify-between"><h3 className={h3 + ' mb-0'}>Items</h3>
                  <button type="button" className="rounded-md border border-line px-2.5 py-1 text-[12px] font-semibold" onClick={() => { touch('lineItems'); setR(o => ({ ...o, lineItems: [...o.lineItems, {}] })); }}>Add row</button></div>
                <div className="overflow-x-auto">
                  <table className="w-full min-w-[440px] text-[13px]">
                    <thead className="text-left text-[11px] text-mut"><tr><th className="pb-1 font-medium">Item</th><th className="w-14 pb-1 text-right font-medium">Qty</th><th className="w-14 pb-1 font-medium">Unit</th><th className="w-20 pb-1 text-right font-medium">Rate</th><th className="w-24 pb-1 text-right font-medium">Amount</th><th className="w-6" /></tr></thead>
                    <tbody>
                      {r.lineItems.map((it, i) => {
                        const bad = it.quantity != null && it.rate != null && it.amount != null && Math.abs(it.quantity * it.rate - it.amount) > 1;
                        const cell = 'h-9 w-full min-w-0 rounded border border-transparent bg-transparent px-1.5 hover:border-line focus:border-[#2a4a3b] focus:bg-white focus:outline-none';
                        return (
                          <tr key={i} className={`border-t border-line-soft ${bad ? 'bg-[#fdf2df]' : ''}`}>
                            <td><input className={cell} value={it.description ?? ''} onChange={e => setItem(i, 'description', e.target.value)} aria-label={`Item ${i + 1}`} /></td>
                            <td><NumInput className={cell + ' text-right'} value={it.quantity} onChange={v => setItem(i, 'quantity', v)} aria-label="Quantity" /></td>
                            <td><input className={cell} value={it.unit ?? ''} onChange={e => setItem(i, 'unit', e.target.value)} aria-label="Unit" /></td>
                            <td><NumInput className={cell + ' text-right'} value={it.rate} onChange={v => setItem(i, 'rate', v)} aria-label="Rate" /></td>
                            <td><NumInput className={cell + ' text-right font-semibold'} value={it.amount} onChange={v => setItem(i, 'amount', v)} aria-label="Amount" /></td>
                            <td><button type="button" className="px-1 text-mut hover:text-[#b3261e]" aria-label={`Remove item ${i + 1}`} onClick={() => { touch('lineItems'); setR(o => ({ ...o, lineItems: o.lineItems.filter((_, j) => j !== i) })); }}>✕</button></td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
                {r.lineItems.length === 0 && <p className="text-[12px] text-mut">No item rows. Add them if you want the bill's items kept.</p>}
                {r.lineItems.length > 0 && <p className="mt-1 text-[12px] text-mut">Items add up to Rs {r.lineItems.reduce((a, i) => a + (i.amount ?? 0), 0).toLocaleString('en-IN', { maximumFractionDigits: 2 })}</p>}
              </section>

              <section className={group}>
                <h3 className={h3}>Totals</h3>
                <div className="grid grid-cols-2 gap-3 min-[460px]:grid-cols-3">
                  {([['subtotal', 'Subtotal'], ['discount', 'Discount'], ['serviceCharge', 'Service charge'], ['vat', 'VAT'], ['advance', 'Advance paid']] as const).map(([k, l]) => (
                    <label key={k}><span className={lab}>{l}</span><NumInput className={inp + ' text-right font-mono'} value={r[k]} onChange={v => set(k, v)} /></label>
                  ))}
                  <label className="col-span-2 min-[460px]:col-span-1"><span className={lab + ' font-semibold text-ink'}>Grand total (Rs)<Low k="total" /></span>
                    <NumInput className={inp + ' border-ink text-right font-mono text-[15px] font-bold'} value={r.total} onFocus={() => showBox('total')} onChange={v => set('total', v)} /></label>
                </div>
                <Under f="total" />
                {p.paid && <p className="mt-2 text-[12px] text-mut">Paid in BillBox: Rs {p.paid.amount} to {p.paid.merchant}.</p>}
              </section>

              <section className={group}>
                <div className="mb-3 flex items-center justify-between"><h3 className={h3 + ' mb-0'}>Other fields on the bill</h3>
                  <button type="button" className="rounded-md border border-line px-2.5 py-1 text-[12px] font-semibold" onClick={() => { touch('extraFields'); setR(o => ({ ...o, extraFields: { ...o.extraFields, [`Field ${Object.keys(o.extraFields).length + 1}`]: '' } })); }}>Add field</button></div>
                {Object.entries(r.extraFields).length === 0 ? <p className="text-[12px] text-mut">Anything else printed or written on the bill (e.g. customer name, table no.).</p> : (
                  <div className="grid gap-2">
                    {Object.entries(r.extraFields).map(([k, v], i) => (
                      <div key={i} className="grid grid-cols-[minmax(0,2fr)_minmax(0,3fr)_auto] gap-2">
                        <input className={inp} value={k} aria-label="Printed label" onChange={e => { touch('extraFields'); const nk = e.target.value; setR(o => ({ ...o, extraFields: Object.fromEntries(Object.entries(o.extraFields).map(([a, b]) => (a === k ? [nk, b] : [a, b]))) })); }} />
                        <input className={inp} value={v ?? ''} aria-label="Value" onChange={e => { touch('extraFields'); setR(o => ({ ...o, extraFields: { ...o.extraFields, [k]: e.target.value } })); }} />
                        <button type="button" className="px-1 text-mut hover:text-[#b3261e]" aria-label="Remove field" onClick={() => { touch('extraFields'); setR(o => { const x = { ...o.extraFields }; delete x[k]; return { ...o, extraFields: x }; }); }}>✕</button>
                      </div>
                    ))}
                  </div>
                )}
              </section>
              {r.anomalies.length > 0 && <section className={group}><h3 className={h3}>Overwritten values</h3>{r.anomalies.map((a, i) => <p key={i} className="text-[12px] text-[#a45f00]">{a.field ? `${a.field}: ` : ''}{a.note}</p>)}</section>}
            </div>
          )}
        </div>

        <div className="sticky bottom-[calc(64px+env(safe-area-inset-bottom))] z-[6] grid flex-none gap-2 border-t border-line bg-[#fbfaf8] px-4 py-3 lg:bottom-0 lg:px-5">
          {needsTick && !blocking.length && (
            <label className="flex items-start gap-2 text-[12px]"><input type="checkbox" className="mt-0.5 size-4 accent-acc" checked={warnOk} onChange={e => setWarnOk(e.target.checked)} />I've checked the problems above against the paper bill.</label>
          )}
          <label className="flex items-start gap-2 text-[12px]"><input type="checkbox" className="mt-0.5 size-4 accent-acc" checked={kept} onChange={e => setKept(e.target.checked)} />I'm keeping the paper bill (IRD asks for it if you win)</label>
          {p.error && <p role="alert" className="rounded-md bg-[#fbe9e7] px-2.5 py-1.5 text-[12px] text-[#b3261e]">{p.error}</p>}
          <div className="flex flex-wrap gap-2">
            <button type="button" className="btn btn-acc min-h-11 flex-1" disabled={!canSave}
              onClick={() => p.onSave({ receipt: { ...r, dateBs: r.dateBs ? normBs(r.dateBs) : r.dateBs }, kept, fingerprint: server.fingerprint, edited: [...edited] })}>
              {p.busy ? 'Saving…' : blocking.length ? 'Fix the problems above to save' : p.saveLabel}</button>
            {p.extraActions}
          </div>
        </div>
      </section>
    </div>
  );
}
