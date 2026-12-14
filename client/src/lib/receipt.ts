/**
 * Everything read from a bill, in the same shape as the server's receipt reader (src/BillBox.ReceiptScan,
 * ExtractedReceipt), plus BillBox's payment method. Converters to and from the simple IRD fields.
 */
import type { BillFields } from './parse';
import { adToBs, bsToAd, normBs, parseBs } from './bsdate';
import type { PayMethod } from './types';

export interface LineItem { description?: string | null; quantityRaw?: string | null; quantity?: number | null; unit?: string | null; rate?: number | null; amount?: number | null }
export interface FullReceipt {
  documentType?: string | null;
  transcription?: string | null;
  fieldBoxes?: Record<string, number[]> | null;
  seller: { name?: string | null; nameNative?: string | null; address?: string | null; pan?: string | null; phones: string[] };
  billNumber?: string | null;
  dateRaw?: string | null; dateCalendar?: string | null; dateBs?: string | null; dateAd?: string | null;
  lineItems: LineItem[];
  subtotal?: number | null; discount?: number | null; serviceCharge?: number | null; vat?: number | null; advance?: number | null; total?: number | null;
  warrantyMonths?: number | null;
  extraFields: Record<string, string | null>;
  anomalies: { field?: string | null; note?: string | null }[];
  fieldConfidence: Record<string, number>;
  isReceipt?: boolean; isLegible?: boolean;
  /** BillBox: how the bill was paid. */
  paymentMethod?: PayMethod | null;
  /** BillBox: numbers printed under each label when the bill shows both. */
  panPrinted?: string | null; vatPrinted?: string | null;
}

export type ScanStatus = 'Verified' | 'NeedsReview' | 'Rejected';
export interface Issue { code: string; field?: string | null; severity: 'Info' | 'Warning' | 'Error'; message: string }
export interface ScanResult {
  status: ScanStatus; templateId: string; templateName: string; matchedBy: string; receipt: FullReceipt;
  issues: Issue[]; imageSha256: string; fingerprint?: string | null; approxDateAd?: string | null; provider: string;
}

export const DOC_TYPES: [string, string][] = [
  ['tax_invoice', 'Tax invoice'], ['abbreviated_tax_invoice', 'Abbreviated tax invoice'], ['cash_memo', 'Cash memo'],
  ['guarantee_card', 'Guarantee card'], ['hotel_bill', 'Hotel bill'], ['restaurant_bill', 'Restaurant bill'], ['estimate', 'Estimate'], ['other', 'Other'],
];

export const emptyReceipt = (): FullReceipt => ({ seller: { phones: [] }, lineItems: [], extraFields: {}, anomalies: [], fieldConfidence: {} });

/** Server reply → a complete receipt object (missing arrays and objects filled in) with both dates. */
export function normalizeReceipt(r: Partial<FullReceipt> | null | undefined): FullReceipt {
  const x: FullReceipt = { ...emptyReceipt(), ...(r ?? {}), seller: { phones: [], ...(r?.seller ?? {}) } };
  x.seller.phones = x.seller.phones ?? [];
  x.lineItems = x.lineItems ?? []; x.extraFields = x.extraFields ?? {}; x.anomalies = x.anomalies ?? []; x.fieldConfidence = x.fieldConfidence ?? {};
  const asAd = (v: string) => { const m = v.replace(/[०-९]/g, c => String('०१२३४५६७८९'.indexOf(c))).match(/^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$/); return m && +m[1] >= 1990 && +m[1] <= 2045 ? `${m[1]}-${m[2].padStart(2, '0')}-${m[3].padStart(2, '0')}` : null; };
  if (x.dateBs && !parseBs(x.dateBs) && asAd(x.dateBs)) { x.dateAd = x.dateAd || asAd(x.dateBs); x.dateBs = null; }
  if (x.dateAd && parseBs(x.dateAd) && !asAd(x.dateAd)) { x.dateBs = x.dateBs || normBs(x.dateAd); x.dateAd = null; }
  if (x.dateBs) x.dateBs = normBs(x.dateBs);
  // The reader keeps only the calendar printed on the bill; fill in the other one exactly.
  if (x.dateBs && !x.dateAd) x.dateAd = bsToAd(x.dateBs);
  if (x.dateAd && !x.dateBs) x.dateBs = adToBs(x.dateAd);
  return x;
}

/** The phone's own reading (BillFields) → the full receipt shape. */
export function fromBillFields(f: BillFields, text?: string): FullReceipt {
  return normalizeReceipt({
    transcription: text ?? null,
    seller: { name: f.shop ?? null, pan: f.pan ?? null, phones: [] },
    billNumber: f.billNo ?? null, dateAd: f.dateAd ?? null, dateBs: f.dateBs ?? null,
    lineItems: (f.items ?? []).map(i => ({ quantity: i.qty ?? null, rate: i.rate ?? null, amount: i.amount })),
    subtotal: f.subTotal ?? null, discount: f.discount ?? null, vat: f.vat ?? null, total: f.amount ?? null,
    paymentMethod: f.method ?? null, panPrinted: f.panPrinted ?? null, vatPrinted: f.vatPrinted ?? null,
  });
}

/** Full receipt → the fields the checks and IRD use. */
export function toBillFields(r: FullReceipt): BillFields {
  const num = (v?: number | null) => (typeof v === 'number' && isFinite(v) ? v : undefined);
  return {
    billNo: r.billNumber?.trim() || undefined, pan: r.seller.pan?.replace(/\D/g, '') || undefined,
    panPrinted: r.panPrinted ?? undefined, vatPrinted: r.vatPrinted ?? undefined,
    dateAd: r.dateAd || undefined, dateBs: r.dateBs || undefined, amount: num(r.total),
    subTotal: num(r.subtotal), discount: num(r.discount), vat: num(r.vat),
    items: r.lineItems.filter(i => num(i.amount)).map(i => ({ amount: i.amount!, qty: num(i.quantity), rate: num(i.rate) })),
    method: r.paymentMethod ?? undefined, shop: r.seller.name || r.seller.nameNative || undefined,
  };
}

export const shopName = (r: FullReceipt) => (r.seller.name || r.seller.nameNative || '').trim();
