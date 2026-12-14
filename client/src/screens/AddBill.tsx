import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, cached, post } from '../lib/api';
import { compress } from '../lib/camera';
import { cancelReminders } from '../lib/notify';
import { cloudAllowed, cloudChoice, readBill, readBillsCloud, setCloudAllowed } from '../lib/ocr';
import { docScanAvailable, scanDocument } from '../lib/docscan';
import { checkPhoto } from '../lib/scanQuality';
import { isPdf, pickBillFile, readPdf } from '../lib/pdf';
import { checkEligibility, parseBill } from '../lib/parse';
import { bsToAd, normBs } from '../lib/bsdate';
import { fromBillFields, normalizeReceipt, shopName, toBillFields, type FullReceipt, type Issue, type ScanResult, type ScanStatus } from '../lib/receipt';
import { store } from '../lib/store';
import type { Config, FeedItem } from '../lib/types';
import { Header, rs, useToast } from '../components/ui';
import Scanner from '../components/Scanner';
import ScanTips from '../components/ScanTips';
import ReceiptReview, { type ReviewSave } from '../components/ReceiptReview';

/** What was read from one bill, ready for review. */
interface Reading { receipt: FullReceipt; status?: ScanStatus | null; templateName?: string | null; issues?: Issue[]; fingerprint?: string | null; source: string }
interface Pending { image: Blob; reading: Reading | null }
type Saved = { entryId: string | null; shop: string; amount: number; cash: boolean };

const byDevice = async (blob: Blob, onPct?: (n: number) => void): Promise<Reading> => {
  const r = await readBill(blob, onPct);
  return { receipt: fromBillFields(r.fields, r.text), source: 'Read on this device' };
};
const byScanner = async (blob: Blob): Promise<Reading> => {
  const fd = new FormData(); fd.append('image', blob, 'bill.jpg');
  const s = await api<ScanResult>('/api/scan', { method: 'POST', body: fd, signal: AbortSignal.timeout(180000) });
  return { receipt: normalizeReceipt(s.receipt), status: s.status, templateName: s.templateName, issues: s.issues, fingerprint: s.fingerprint, source: `Read by ${s.provider}` };
};
/** The PDF's own text is exact: it wins for the IRD fields; the AI reading fills in the rest (items, shop details). */
function mergeText(ai: Reading, text: Reading): Reading {
  const t = text.receipt, r: FullReceipt = { ...ai.receipt, seller: { ...ai.receipt.seller } };
  if (t.billNumber) r.billNumber = t.billNumber;
  if (t.seller.pan) r.seller.pan = t.seller.pan;
  if (t.dateAd) r.dateAd = t.dateAd;
  if (t.dateBs) r.dateBs = t.dateBs;
  for (const k of ['total', 'subtotal', 'vat', 'discount'] as const) if (t[k] != null) r[k] = t[k];
  r.transcription = t.transcription ?? r.transcription;
  const merged = normalizeReceipt(r), k = (x: FullReceipt) => `${x.seller.pan}|${x.billNumber}|${x.dateAd}`;
  // The reader's duplicate check was for the fields it read; if the PDF text corrected them, it no longer applies.
  const issues = k(merged) === k(normalizeReceipt(ai.receipt)) ? ai.issues : (ai.issues ?? []).filter(i => i.code !== 'DUPLICATE');
  return { ...ai, receipt: merged, issues, status: ai.status === 'Rejected' && issues !== ai.issues ? 'NeedsReview' : ai.status, source: `${ai.source} · checked against the PDF text` };
}

export default function AddBill() {
  const nav = useNavigate(), qc = useQueryClient(), toast = useToast();
  // /scan/:pid = the bill for an eSewa/Khalti payment: shop, amount and payment type come from the payment.
  const { pid } = useParams();
  const feed = useQuery({ queryKey: ['feed'], queryFn: () => cached<FeedItem[]>('/api/feed'), enabled: !!pid });
  const cfg = useQuery({ queryKey: ['config'], queryFn: () => cached<Config>('/api/config'), staleTime: 300_000 });
  const scanner = useQuery({ queryKey: ['scan-status'], queryFn: () => api<{ enabled: boolean; providers: string[] }>('/api/scan/status'), staleTime: 300_000, retry: 0 });
  const pay = pid ? feed.data?.find(i => i.kind === 'payment' && i.id === pid) : undefined;
  const aiAvailable = !!(scanner.data?.enabled || cfg.data?.cloudOcr);

  const [step, setStep] = useState<'tips' | 'scan' | 'check' | 'reading' | 'review' | 'batchDone'>('tips');
  const tipsSeen = !!store.get('bb-scan-tips');
  const [native, setNative] = useState<boolean | null>(null);
  const [cloudAsk, setCloudAsk] = useState(false);
  const [photo, setPhoto] = useState<Blob | null>(null);
  const [preview, setPreview] = useState('');
  const [issues, setIssues] = useState<string[]>([]);
  const [pct, setPct] = useState(0);
  const [reading, setReading] = useState<Reading | null>(null);
  const [queue, setQueue] = useState<Pending[]>([]);
  const [batch, setBatch] = useState<{ total: number; at: number; saved: Saved[]; skipped: number } | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');

  useEffect(() => { docScanAvailable().then(setNative); }, []);
  useEffect(() => { if (aiAvailable && cloudChoice() === null) { setCloudAsk(true); setStep('tips'); } }, [aiAvailable]);
  const useAi = () => !!scanner.data?.enabled && cloudAllowed() && navigator.onLine;

  /** Best reading of one picture: the server's reader (when allowed), else this device. */
  async function readImage(blob: Blob): Promise<Reading> {
    if (useAi()) { setPct(35); try { return await byScanner(blob); } catch (e) { toast(`${(e as Error).message} Reading on this device instead.`); } }
    try { return await byDevice(blob, setPct); }
    catch { toast('Could not read the bill. Type the details from the paper.'); return { receipt: normalizeReceipt(null), source: 'Typed by hand' }; }
  }

  /** iPhone: Apple's document camera (guides the user, auto-captures, straightens). Otherwise: our live scanner. */
  async function startScan() {
    store.set('bb-scan-tips', '1'); setErr('');
    if (native) {
      setStep('scan');
      try { const b = await scanDocument(); if (b) await onCapture(b, true); else setStep('tips'); }
      catch (e) { toast((e as Error).message); setNative(false); }
      return;
    }
    setStep('scan');
  }

  /** A file from Files/Finder: a PDF (one or several bills) or a photo. */
  async function onFile(file: Blob | null) {
    if (!file) return;
    if (!isPdf(file)) return onCapture(file, false);
    setStep('reading'); setPct(10);
    try {
      const pdf = await readPdf(file);
      const items: Pending[] = [];
      for (const b of pdf.bills) {
        if (b.text.replace(/\s/g, '').length > 40) {
          const text: Reading = { receipt: fromBillFields(parseBill(b.text), b.text), source: "Read from the PDF's text" };
          let r = text;
          if (useAi()) { try { r = mergeText(await byScanner(b.image), text); } catch { /* the text reading is enough */ } }
          items.push({ image: b.image, reading: r });
        } else if (!useAi() && cfg.data?.cloudOcr && cloudAllowed()) {
          // Scanned page and only the simple AI reader is set up: it can still split several bills on one picture.
          try {
            const found = await readBillsCloud(b.image);
            found.forEach(f => items.push({ image: b.image, reading: { receipt: fromBillFields(f.fields, f.text), source: 'Read by Gemini' } }));
            if (found.length) continue;
          } catch { /* read it below */ }
          items.push({ image: b.image, reading: null });
        } else items.push({ image: b.image, reading: null });
        setPct(Math.min(90, 10 + Math.round((80 * items.length) / Math.max(1, pdf.bills.length))));
      }
      if (!items.length) throw new Error('no bills found in it');
      if (items.length > 1) { setBatch({ total: items.length, at: 1, saved: [], skipped: 0 }); toast(`Found ${items.length} bills in this PDF. Check them one by one.`); }
      await loadBill(items[0]); setQueue(items.slice(1));
    } catch (e) { toast(`Couldn't open that PDF: ${(e as Error).message}`); setStep('tips'); }
  }

  /** Every photo is checked before reading: dark, blurry, glare, too small, tilted → offer a retake. */
  async function onCapture(blob: Blob, cropped: boolean, force = false) {
    const small = await compress(blob);
    setPhoto(small); setPreview(URL.createObjectURL(small));
    if (!force) { const found = await checkPhoto(small, cropped); if (found.length) { setIssues(found); setStep('check'); return; } }
    setStep('reading'); setPct(0);
    show(await readImage(small));
  }

  function show(r: Reading) {
    if (pay) { r.receipt.seller.name = r.receipt.seller.name || pay.merchantName; r.receipt.paymentMethod = 'wallet'; if (r.receipt.total == null) r.receipt.total = pay.amount; }
    setReading(r); setErr(''); setStep('review'); window.scrollTo({ top: 0 });
  }

  async function loadBill(b: Pending) {
    setPhoto(b.image); setPreview(URL.createObjectURL(b.image));
    if (b.reading) show(b.reading);
    else { setStep('reading'); setPct(0); show(await readImage(b.image)); }
  }

  async function next(saved?: Saved) {
    if (!batch) return;
    const b = { ...batch, saved: saved ? [...batch.saved, saved] : batch.saved, skipped: saved ? batch.skipped : batch.skipped + 1 };
    if (!queue.length) { setBatch(b); setStep('batchDone'); return; }
    setBatch({ ...b, at: b.at + 1 });
    const [first, ...rest] = queue; setQueue(rest);
    await loadBill(first);
  }

  async function save(s: ReviewSave) {
    if (!photo) return;
    const r = s.receipt, f = toBillFields(r);
    const dateAd = r.dateAd || (r.dateBs ? bsToAd(r.dateBs) : null);
    const elig = checkEligibility({ pan: f.pan, amount: f.amount, method: f.method, shop: shopName(r) });
    setBusy(true); setErr('');
    const fd = new FormData();
    fd.append('image', photo, 'bill.jpg');
    fd.append('merchantName', shopName(r) || 'Unknown shop'); fd.append('billNo', f.billNo ?? ''); fd.append('sellerPan', f.pan ?? '');
    fd.append('amount', String(f.amount ?? '')); fd.append('billDate', dateAd ?? ''); fd.append('billDateBs', r.dateBs ? normBs(r.dateBs) : '');
    fd.append('payMethod', r.paymentMethod ?? 'cash'); fd.append('keptOriginal', String(s.kept));
    fd.append('details', JSON.stringify({ ...r, editedFields: s.edited }));
    if (s.fingerprint) fd.append('fingerprint', s.fingerprint);
    if (pid) fd.append('paymentId', pid);
    try {
      const res = await api<{ id: string; entryId: string | null }>('/api/receipts', { method: 'POST', body: fd });
      if (pid) cancelReminders(pid);
      await qc.invalidateQueries({ queryKey: ['feed'] });
      toast('Bill saved');
      if (batch) { await next({ entryId: res.entryId, shop: shopName(r), amount: f.amount ?? 0, cash: elig.manual }); return; }
      // Cash bills go straight to the IRD confirmation; the rest are already in the draw.
      nav(res.entryId ? (elig.manual && !pid ? `/entry/${res.entryId}/ird` : `/entry/${res.entryId}`) : '/', { replace: true });
    } catch (x) { setErr((x as Error).message); } finally { setBusy(false); }
  }

  const noBill = async () => {
    if (!pid) return;
    try { await post(`/api/payments/${encodeURIComponent(pid)}/no-bill`); cancelReminders(pid); await qc.invalidateQueries({ queryKey: ['feed'] }); toast('Reminders stopped'); nav('/', { replace: true }); }
    catch (x) { toast((x as Error).message); }
  };
  const restart = () => { setReading(null); setBatch(null); setQueue([]); setStep('tips'); };

  if (step === 'tips') return (
    <ScanTips compact={tipsSeen} cloudAsk={cloudAsk} onCancel={() => nav(-1)} onStart={startScan}
      onFile={() => { store.set('bb-scan-tips', '1'); pickBillFile().then(onFile); }}
      onCloud={allow => { setCloudAllowed(allow); setCloudAsk(false); }} />
  );

  if (step === 'scan') return (
    <>
      {native === false && <Scanner onCapture={(b, checked) => (isPdf(b) ? onFile(b) : onCapture(b, checked))} onCancel={() => setStep('tips')} />}
      {native !== false && <div className="grid min-h-dvh place-items-center text-mut">Opening the camera…</div>}
      {pay && native === false && <div className="fixed inset-x-0 bottom-28 z-[60] text-center"><button className="rounded-full bg-black/70 px-4 py-2 text-sm font-bold text-white" onClick={noBill}>The shop didn't give me a bill</button></div>}
    </>
  );

  if (step === 'check') return (
    <>
      <Header title="Check the photo" back={() => setStep('scan')} />
      <div className="space-y-4 px-4 pb-6 lg:max-w-2xl">
        {preview && <img src={preview} alt="Your bill" className="max-h-80 w-full rounded-2xl border border-line bg-card object-contain" />}
        <section className="card space-y-2 border-warn/50" role="alert">
          <h2 className="font-bold text-warn">This photo may be hard to read</h2>
          {issues.map(i => <p key={i} className="flex gap-2 text-sm"><span className="font-black text-warn" aria-hidden>!</span><span>{i}</span></p>)}
        </section>
        <button className="btn btn-acc" onClick={() => (native ? startScan() : setStep('scan'))}>Retake the photo</button>
        <button className="btn btn-alt" onClick={() => photo && onCapture(photo, true, true)}>Use this photo anyway</button>
      </div>
    </>
  );

  if (step === 'reading') return (
    <>
      <Header title="Reading the bill…" back={restart} />
      <div className="space-y-4 px-4 pb-6 lg:max-w-2xl">
        {preview && <img src={preview} alt="Your bill" className="max-h-72 w-full rounded-2xl border border-line bg-card object-contain" />}
        <div className="card" aria-live="polite">
          <p className="font-bold">{useAi() ? 'Reading every field on the bill…' : 'Reading the bill on this device…'} {pct > 0 && `${pct}%`}</p>
          <div className="mt-2 h-2 overflow-hidden rounded-full bg-line"><div className="h-full bg-acc transition-[width]" style={{ width: `${Math.max(pct, 8)}%` }} /></div>
          <p className="mt-2 text-sm text-mut">{useAi() ? 'Shop, bill, items and totals. This takes a few seconds.' : 'The first read loads the English and Nepali models and takes a little longer.'}</p>
        </div>
      </div>
    </>
  );

  if (step === 'batchDone' && batch) {
    const cash = batch.saved.filter(x => x.cash && x.entryId);
    return (
      <>
        <Header title="Bills saved" back={() => nav('/')} />
        <div className="space-y-4 px-4 pb-6 lg:max-w-2xl">
          <section className="card text-center">
            <div className="mx-auto mb-2 grid size-14 place-items-center rounded-full bg-okbg text-2xl text-ok" aria-hidden>✓</div>
            <p className="text-lg font-bold">{batch.saved.length} of {batch.total} bills saved</p>
            {batch.skipped > 0 && <p className="text-sm text-mut">{batch.skipped} skipped</p>}
          </section>
          <section className="card !py-1">
            {batch.saved.map((x, i) => (
              <div key={i} className="flex items-center justify-between gap-2 border-b border-line py-2.5 last:border-0">
                <span className="min-w-0 truncate font-bold">{x.shop}</span>
                <span className="flex shrink-0 items-center gap-2"><span className="mono text-sm">{rs(x.amount)}</span>
                  {x.cash && x.entryId && <Link to={`/entry/${x.entryId}/ird`} className="pill bg-warnbg text-warn">Enrol on IRD</Link>}</span>
              </div>
            ))}
          </section>
          {cash.length > 0 && <p className="text-sm text-mut">{cash.length} cash bill{cash.length > 1 ? 's need' : ' needs'} enrolling on IRD for a coupon. Tap <b>Enrol on IRD</b> on each.</p>}
          {cash[0]?.entryId && <Link to={`/entry/${cash[0].entryId}/ird`} className="btn btn-acc">Enrol the first one on IRD</Link>}
          <Link to="/" className="btn btn-alt">Go to my bills</Link>
        </div>
      </>
    );
  }

  if (step === 'review' && reading && preview) {
    const cashNext = (reading.receipt.paymentMethod ?? 'cash') === 'cash' && !pay;
    return (
      <>
        <Header title={batch ? `Check bill ${batch.at} of ${batch.total}` : pay ? `Bill for ${pay.merchantName}` : 'Check the details'} back={restart}
          right={batch ? <button type="button" className="text-sm font-bold text-mut" onClick={() => next()}>Skip this bill</button> : undefined} />
        <div className="lg:px-4">
          <ReceiptReview key={`${batch?.at ?? 0}-${preview}`} image={preview} receipt={reading.receipt} status={reading.status} templateName={reading.templateName}
            issues={reading.issues} fingerprint={reading.fingerprint} source={reading.source} revalidate={!!scanner.data?.enabled}
            paid={pay ? { merchant: pay.merchantName, amount: pay.amount } : null} busy={busy} error={err} onSave={save}
            saveLabel={batch ? (queue.length ? `Save · next bill (${batch.at + 1} of ${batch.total})` : 'Save the last bill') : cashNext ? 'Save and continue to IRD' : 'Save bill'}
            extraActions={!batch && <button type="button" className="btn btn-alt min-h-11 !w-auto px-4" onClick={restart}>Scan again</button>} />
        </div>
      </>
    );
  }
  return null;
}
