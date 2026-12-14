/** Offline OCR: tesseract.js with English + Nepali models bundled in public/vendor/tesseract. */
import { createWorker, type Worker } from 'tesseract.js';
import { api } from './api';
import { store } from './store';
import { parseBill, type BillFields } from './parse';

let workerP: Promise<Worker> | null = null;
let progress: ((pct: number) => void) | null = null;

function getWorker(): Promise<Worker> {
  if (workerP) return workerP;
  const base = new URL('vendor/tesseract/', document.baseURI).href;
  workerP = createWorker(['eng', 'nep'], 1, {
    workerPath: base + 'worker.min.js',
    corePath: base + 'core',
    langPath: base + 'lang',
    gzip: true,
    logger: m => { if (progress && m.status === 'recognizing text') progress(Math.round(m.progress * 100)); },
  }).then(async w => {
    await w.setParameters({ tessedit_pageseg_mode: '4' as never, preserve_interword_spaces: '1' });
    return w;
  }).catch(e => { workerP = null; throw e; });
  return workerP;
}

/** Grayscale + 2% contrast stretch, scaled to 1400–2000 px wide (bills are small print). */
async function prepare(blob: Blob): Promise<HTMLCanvasElement> {
  const url = URL.createObjectURL(blob);
  try {
    const img = await new Promise<HTMLImageElement>((ok, no) => { const i = new Image(); i.onload = () => ok(i); i.onerror = () => no(new Error('Could not read the photo.')); i.src = url; });
    const s = Math.min(2000, Math.max(1400, img.naturalWidth)) / img.naturalWidth;
    const c = document.createElement('canvas');
    c.width = Math.round(img.naturalWidth * s); c.height = Math.round(img.naturalHeight * s);
    const g = c.getContext('2d', { willReadFrequently: true })!;
    g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height); g.drawImage(img, 0, 0, c.width, c.height);
    const d = g.getImageData(0, 0, c.width, c.height), p = d.data, hist = new Uint32Array(256);
    for (let i = 0; i < p.length; i += 4) { const y = (p[i] * 299 + p[i + 1] * 587 + p[i + 2] * 114) / 1000 | 0; p[i] = y; hist[y]++; }
    const n = p.length / 4; let lo = 0, hi = 255, acc = 0;
    for (let v = 0; v < 256; v++) { acc += hist[v]; if (acc > n * 0.02) { lo = v; break; } }
    acc = 0; for (let v = 255; v >= 0; v--) { acc += hist[v]; if (acc > n * 0.02) { hi = v; break; } }
    const span = Math.max(1, hi - lo);
    for (let i = 0; i < p.length; i += 4) { const y = Math.max(0, Math.min(255, (p[i] - lo) * 255 / span)); p[i] = p[i + 1] = p[i + 2] = y; }
    g.putImageData(d, 0, 0);
    return c;
  } finally { URL.revokeObjectURL(url); }
}

export interface OcrResult { text: string; confidence: number; fields: BillFields; source: 'device' | 'cloud' }

/** On the phone, offline: printed English and Nepali. */
export async function readBill(blob: Blob, onProgress?: (pct: number) => void): Promise<OcrResult> {
  progress = onProgress ?? null;
  try {
    const [w, canvas] = await Promise.all([getWorker(), prepare(blob)]);
    const { data } = await w.recognize(canvas);
    return { text: data.text, confidence: data.confidence, fields: parseBill(data.text), source: 'device' };
  } finally { progress = null; }
}

/** Server-side Google Vision: handwriting and hard-to-read Nepali. Only when the user has allowed it. */
export async function readBillCloud(blob: Blob): Promise<OcrResult> {
  const fd = new FormData(); fd.append('image', blob, 'bill.jpg');
  const r = await api<{ text: string; fields: AiFields | null }>('/api/ocr', { method: 'POST', body: fd, signal: AbortSignal.timeout(45000) });
  return { text: r.text, confidence: 100, fields: mergeAi(parseBill(r.text), r.fields), source: 'cloud' };
}

/** Several bills on one picture (e.g. a scanned page with three receipts). One result per bill found. */
export async function readBillsCloud(blob: Blob): Promise<OcrResult[]> {
  const fd = new FormData(); fd.append('image', blob, 'bill.jpg');
  const r = await api<{ bills: { text: string; fields: AiFields | null }[] }>('/api/ocr?multi=1', { method: 'POST', body: fd, signal: AbortSignal.timeout(60000) });
  return (r.bills ?? []).map(b => ({ text: b.text, confidence: 100, fields: mergeAi(parseBill(b.text), b.fields), source: 'cloud' as const }));
}

/** What the Gemini reader returns (null when the bill doesn't show it). */
export interface AiFields {
  shop?: string | null; billNo?: string | null; panPrinted?: string | null; vatPrinted?: string | null;
  dateAd?: string | null; dateBs?: string | null; subTotal?: number | null; discount?: number | null; taxable?: number | null;
  vat?: number | null; total?: number | null; paymentMethod?: string | null;
  items?: { name?: string; qty?: number | null; rate?: number | null; amount: number }[] | null;
}

/** AI-read fields win where they're well-formed; the text parser fills the gaps. */
export function mergeAi(parsed: BillFields, ai: AiFields | null | undefined): BillFields {
  if (!ai) return parsed;
  const pan9 = (v?: string | null) => { const d = (v ?? '').replace(/\D/g, ''); return d.length === 9 ? d : undefined; };
  const num = (v?: number | null) => (typeof v === 'number' && isFinite(v) && v > 0 ? v : undefined);
  const f: BillFields = { ...parsed };
  if (ai.shop?.trim()) f.shop = ai.shop.trim();
  if (ai.billNo?.trim()) f.billNo = ai.billNo.trim();
  const p = pan9(ai.panPrinted), v = pan9(ai.vatPrinted);
  if (p || v) { f.panPrinted = p; f.vatPrinted = v; f.pan = p ?? v; }
  if (ai.dateAd && /^\d{4}-\d{2}-\d{2}$/.test(ai.dateAd)) f.dateAd = ai.dateAd;
  if (ai.dateBs && /^\d{4}\/\d{2}\/\d{2}$/.test(ai.dateBs)) f.dateBs = ai.dateBs;
  f.subTotal = num(ai.subTotal) ?? f.subTotal; f.discount = num(ai.discount) ?? f.discount;
  f.taxable = num(ai.taxable) ?? f.taxable; f.vat = num(ai.vat) ?? f.vat;
  if (num(ai.total)) { f.amount = ai.total!; f.amountRead = undefined; }
  if (ai.paymentMethod && ['cash', 'card', 'qr', 'wallet', 'other'].includes(ai.paymentMethod)) f.method = ai.paymentMethod as BillFields['method'];
  if (ai.items?.length) f.items = ai.items.filter(i => num(i.amount)).map(i => ({ amount: i.amount, qty: num(i.qty), rate: num(i.rate) }));
  return f;
}

/** null = not asked yet. */
export const cloudChoice = (): boolean | null => { const v = store.get('bb-cloud-ocr'); return v === '1' ? true : v === '0' ? false : null; };
export const cloudAllowed = () => cloudChoice() === true;
export const setCloudAllowed = (v: boolean) => store.set('bb-cloud-ocr', v ? '1' : '0');

/** Fields IRD needs that a reading is missing. */
export const missingIrdFields = (f: BillFields) =>
  (['billNo', 'pan', 'amount'] as const).filter(k => !f[k]).concat(!f.dateAd && !f.dateBs ? ['date' as never] : []);

export const warmOcr = () => { getWorker().catch(() => null); };
