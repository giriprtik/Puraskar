/**
 * Bill parser: pulls the fields IRD's prize form asks for out of OCR text, then cross-checks them.
 *   Required by IRD: Bill No. · Seller PAN (= VAT number in Nepal) · Bill date · Billed total.
 *   Also read for checking: sub-total, discount, taxable amount, VAT, item lines, payment type, shop name.
 * Pure and synchronous so it is unit-tested in Node (parse.test.ts).
 */
import type { PayMethod } from './types';

export interface BillItem { qty?: number; rate?: number; amount: number }
export interface BillFields {
  billNo?: string;
  /** Seller's 9-digit PAN/VAT number: the one IRD asks for. */
  pan?: string;
  /** What the bill printed under each label (they're the same number in Nepal, so they must match). */
  panPrinted?: string; vatPrinted?: string;
  dateAd?: string; dateBs?: string;
  amount?: number; amountRead?: number;
  subTotal?: number; discount?: number; taxable?: number; vat?: number;
  items?: BillItem[];
  method?: PayMethod; shop?: string;
}

const DEV = '०१२३४५६७८९';
export const devToAscii = (s: string) => s.replace(/[०-९]/g, c => String(DEV.indexOf(c)));
const BUYER = /(buyer|purchaser|customer|client|ग्राहक|(?<!वि)क्रेता|खरिद\s*कर्ता)/i;
// PAN and VAT numbers are the same 9-digit registration number. A VAT bill may print either label, or both.
const PAN_ID = /(\bp\.?\s*a\.?\s*n\b|प्यान|पान\s*(नं|न\.|नम्बर)|स्थायी\s*लेखा|स्था\.?\s*ले\.?\s*नं|reg(istration)?\.?\s*no)/i;
const VAT_ID = /(\bvat\s*(no|num|number|reg|regd|registration|#|:)|\bvat\s*\/\s*pan|भ्याट\s*(नं|नम्बर|दर्ता)|मू\.?\s*अ\.?\s*कर\s*(दर्ता\s*)?(नं|नम्बर))/i;
const INV_LABEL = /(invoice|inv\b|bill|बिल|बीजक|इनभ्वाइस)\s*(no|num|number|#|नं|नम्बर|संख्या)?\.?\s*[:\-.#]?\s*/i;
const INV_VALUE = /(?:invoice|inv|bill|बिल|बीजक|इनभ्वाइस)\s*(?:no|num|number|#|नं|नम्बर|संख्या)\.?\s*[:\-.#]?\s*([A-Za-z0-9][A-Za-z0-9\-/]{0,24})/i;
const DATE_LABEL = /(date|dated|मिति|miti|दिन)/i;
const TOTALS = [
  /grand\s*total|net\s*payable|amount\s*payable|total\s*payable|कुल\s*जम्मा|जम्मा\s*रकम|net\s*total|net\s*amount|total\s*amount|bill\s*amount|मूल्य\s*जम्मा/i,
  /\btotal\b|जम्मा|कुल/i,
];
const NOT_TOTAL = /(sub\s*-?\s*total|उप\s*-?\s*जम्मा|total\s*(qty|quantity|items?)|discount|छुट|vat\s*amount|taxable|कर\s*योग्य|tender|change|cash\s*received|paid\s*amount|balance|फिर्ता)/i;
const SUBTOTAL = /(sub\s*-?\s*total|उप\s*-?\s*जम्मा)/i;
const DISCOUNT = /(discount|छुट)/i;
const TAXABLE = /(taxable|कर\s*योग्य)/i;
const VAT_AMT = /(\bvat\b(?!\s*(no|num|number|reg|registration|#|\/))|मू\.?\s*अ\.?\s*कर|भ्याट)(?!\s*(नं|नम्बर|दर्ता))/i;

/** Digits OCR confuses inside numbers: O→0, l/I/|→1, S→5, B→8. */
const fixDigits = (s: string) => s.replace(/[Oo]/g, '0').replace(/[Il|]/g, '1').replace(/S/g, '5').replace(/B/g, '8');
function money(s: string): number[] {
  s = s.replace(/(\d),(\d{2})(?![\d,])/g, '$1.$2'); // "300,00" → 300.00 (decimal comma); keeps 1,25,000.00
  return [...s.matchAll(/(?:rs\.?|npr|रु\.?)?\s*(\d{1,3}(?:,\d{2,3})+(?:\.\d{1,2})?|\d+\.\d{1,2}|\d{1,7})(?![\d%])/gi)]
    .map(x => parseFloat(x[1].replace(/,/g, ''))).filter(v => v > 0 && v < 1e7);
}
const validAd = (y: number, m: number, d: number) => y >= 2015 && y <= 2040 && m >= 1 && m <= 12 && d >= 1 && d <= 31;
const validBs = (y: number, m: number, d: number) => y >= 2070 && y <= 2099 && m >= 1 && m <= 12 && d >= 1 && d <= 32;
const pad = (n: number) => String(n).padStart(2, '0');
const r2 = (n: number) => Math.round(n * 100) / 100;
const near = (a: number, b: number, tol = 1) => Math.abs(a - b) <= tol;

/** The 9-digit number on a labelled line, or on the next line. */
function idOn(lines: string[], i: number, label: RegExp): string | undefined {
  for (const l of [lines[i].replace(label, ' '), lines[i + 1] ?? '']) {
    const m = fixDigits(l).replace(/(\d)[\s\-.](?=\d)/g, '$1').match(/(?<!\d)(\d{9})(?!\d)/);
    if (m) return m[1];
  }
}
/** Last amount on the first line matching `re` (or on the next line). */
function amountOn(lines: string[], re: RegExp, not?: RegExp): number | undefined {
  for (let i = 0; i < lines.length; i++) {
    if (!re.test(lines[i]) || (not && not.test(lines[i]))) continue;
    const v = money(fixDigits(lines[i].replace(re, ' ').replace(/\d+(\.\d+)?\s*%/g, ' ')));
    const w = v.length ? v : money(fixDigits(lines[i + 1] ?? ''));
    if (w.length) return w[w.length - 1];
  }
}

export function parseBill(raw: string): BillFields {
  const text = devToAscii(raw || '');
  const lines = text.split(/\r?\n/).map(l => l.replace(/\s+/g, ' ').trim()).filter(Boolean);
  const f: BillFields = {};

  // Seller PAN / VAT number: labelled lines that aren't the buyer's.
  for (let i = 0; i < lines.length; i++) {
    if (BUYER.test(lines[i])) continue;
    if (!f.vatPrinted && VAT_ID.test(lines[i])) f.vatPrinted = idOn(lines, i, VAT_ID);
    else if (!f.panPrinted && PAN_ID.test(lines[i])) f.panPrinted = idOn(lines, i, PAN_ID);
  }
  f.pan = f.panPrinted ?? f.vatPrinted;
  if (!f.pan) {
    const top = lines.slice(0, Math.ceil(lines.length * 0.6)).filter(l => !BUYER.test(l)).join(' ');
    const m = top.match(/(?<![\d+])(\d{9})(?!\d)/);
    if (m) f.pan = m[1];
  }

  for (const l of lines) {
    if (!INV_LABEL.test(l)) continue;
    const m = l.match(INV_VALUE);
    if (m && /\d/.test(m[1]) && !/^(date|miti)$/i.test(m[1])) { f.billNo = m[1].replace(/[.\-/]+$/, ''); break; }
  }

  // Dates: AD (2015–2040) and BS (2070–2099); date-labelled lines first.
  const dates: { y: number; m: number; d: number; label: boolean; i: number }[] = [];
  lines.forEach((l, i) => {
    const s = fixDigits(l), label = DATE_LABEL.test(l);
    for (const m of s.matchAll(/(?<!\d)(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})(?!\d)/g)) dates.push({ y: +m[1], m: +m[2], d: +m[3], label, i });
    for (const m of s.matchAll(/(?<!\d)(\d{1,2})[-/.](\d{1,2})[-/.](\d{4})(?!\d)/g)) dates.push({ y: +m[3], m: +m[2], d: +m[1], label, i });
  });
  dates.sort((a, b) => (Number(b.label) - Number(a.label)) || (a.i - b.i));
  const ad = dates.find(x => validAd(x.y, x.m, x.d)), bs = dates.find(x => validBs(x.y, x.m, x.d));
  if (ad) f.dateAd = `${ad.y}-${pad(ad.m)}-${pad(ad.d)}`;
  if (bs) f.dateBs = `${bs.y}/${pad(bs.m)}/${pad(bs.d)}`;

  // Amount lines
  f.subTotal = amountOn(lines, SUBTOTAL);
  f.discount = amountOn(lines, DISCOUNT);
  f.taxable = amountOn(lines, TAXABLE);
  f.vat = amountOn(lines, VAT_AMT, /(\d{9})/);
  for (const re of TOTALS) {
    const hits: number[] = [];
    lines.forEach((l, i) => {
      if (!re.test(l) || NOT_TOTAL.test(l)) return;
      const v = money(fixDigits(l.replace(re, ' ')));
      const w = v.length ? v : money(fixDigits(lines[i + 1] ?? ''));
      if (w.length) hits.push(w[w.length - 1]);
    });
    if (hits.length) { f.amount = Math.max(...hits); break; }
  }

  // Item lines: everything above the first totals line that ends in a money amount ("... 900.00").
  const firstTotal = lines.findIndex(l => SUBTOTAL.test(l) || (TOTALS.some(re => re.test(l)) && !/total\s*(qty|quantity|items?)/i.test(l)));
  const items: BillItem[] = [];
  for (const l of lines.slice(0, firstTotal < 0 ? lines.length : firstTotal)) {
    if (PAN_ID.test(l) || VAT_ID.test(l) || DATE_LABEL.test(l) || INV_LABEL.test(l) || NOT_TOTAL.test(l)) continue;
    if (!/\.\d{2}\s*$|,\d{2}\s*$/.test(l)) continue;
    const body = fixDigits(l.replace(/^[^\d]*?(\d+\s*(kg|के\.?जी|g|gm|l|ltr|लि|ml|pcs|nos|pkt)\.?)(?=\s)/i, ''));
    const nums = money(body);
    if (!nums.length) continue;
    const amount = nums[nums.length - 1];
    const it: BillItem = { amount };
    // Only treat numbers as quantity × rate when the rate is printed as money too ("2 45.00 90.00"),
    // so sizes like "1L" or "5kg" that OCR left behind aren't mistaken for quantities.
    if (nums.length >= 3 && (body.match(/\d\.\d{2}\b/g) ?? []).length >= 2) { it.qty = nums[nums.length - 3]; it.rate = nums[nums.length - 2]; }
    items.push(it);
  }
  if (items.length) f.items = items;
  const itemSum = r2(items.reduce((a, b) => a + b.amount, 0));

  // A total that is one digit off the item sum was misread (e.g. a bold Devanagari १ read as 2) unless the bill has VAT.
  if (f.amount && items.length >= 2 && !f.vat && itemSum !== f.amount) {
    const a = f.amount.toFixed(2), b = itemSum.toFixed(2);
    if (a.length === b.length && [...a].filter((c, i) => c !== b[i]).length === 1) { f.amountRead = f.amount; f.amount = itemSum; }
  }
  // No total line read: rebuild it from the parts.
  if (!f.amount && f.subTotal) f.amount = r2(f.subTotal - (f.discount ?? 0) + (f.vat ?? 0));
  if (!f.amount && itemSum > 0) f.amount = itemSum;

  const all = text.toLowerCase();
  if (/fonepay|\bqr\b|scan\s*(&|and)?\s*pay|nepal\s*pay/.test(all)) f.method = 'qr';
  else if (/esewa|e-sewa|khalti|ime\s*pay|connect\s*ips|mobile\s*banking|wallet/.test(all)) f.method = 'wallet';
  else if (/\bcard\b|visa|master\s*card|\bpos\b|debit|credit\s*card/.test(all)) f.method = 'card';
  else if (/\bcash\b|नगद/.test(all)) f.method = 'cash';

  const skip = /(tax\s*invoice|abbreviated|invoice|estimate|bill\s*of|\bpan\b|\bvat\b|phone|tel\b|mobile|date|मिति|email|www\.|@|^\d)/i;
  const shop = lines.slice(0, 6).find(l => /[A-Za-zऀ-ॿ]{3}/.test(l) && !skip.test(l) && l.length <= 60);
  if (shop) f.shop = (/[\u0900-\u097F]/.test(shop) ? shop.replace(/^[A-Za-z]{1,4}\s+/, '') : shop).replace(/[^\p{L}\p{M}\p{N}&.,'()\- ]/gu, '').trim();

  return f;
}

// ---------- cross-checks ----------
export type CheckState = 'ok' | 'warn' | 'fail';
export interface Check { id: string; state: CheckState; label: string }

/**
 * Checks the fields IRD needs and the bill's own arithmetic. 'fail' blocks saving, 'warn' asks the user to look again.
 * ASSUMPTION: A22 — VAT is 13% of the taxable amount; bills round to the rupee, so ±1 is allowed.
 * ASSUMPTION: A23 — PAN/VAT numbers are 9 digits; there's no public checksum, so the number is checked for shape
 * and agreement only. Whether it's a real registered PAN is checked on IRD's own form when the coupon is generated.
 */
export function crossCheck(f: BillFields, today = new Date()): Check[] {
  const c: Check[] = [];
  const add = (id: string, state: CheckState, label: string) => c.push({ id, state, label });

  if (!f.billNo) add('billNo', 'fail', 'Bill number missing.');
  if (!f.pan) add('pan', 'fail', 'Seller PAN/VAT number missing. A bill without the seller\'s PAN can\'t enter the draw.');
  else if (!/^\d{9}$/.test(f.pan)) add('pan', 'fail', 'Seller PAN/VAT number must be 9 digits.');
  else if (/^(\d)\1{8}$/.test(f.pan) || f.pan === '123456789') add('pan', 'fail', 'That PAN/VAT number doesn\'t look real.');
  else add('pan', 'ok', `Seller PAN/VAT ${f.pan}`);
  if (f.panPrinted && f.vatPrinted)
    add('panvat', f.panPrinted === f.vatPrinted ? 'ok' : 'fail', f.panPrinted === f.vatPrinted
      ? 'PAN and VAT numbers on the bill match.'
      : `The bill shows PAN ${f.panPrinted} and VAT ${f.vatPrinted}. They should be the same number: check which is the seller's.`);

  if (!f.dateAd) add('date', 'fail', 'Bill date missing.');
  else {
    const d = new Date(f.dateAd + 'T00:00:00'), days = (today.getTime() - d.getTime()) / 86400000;
    if (days < -1) add('date', 'fail', 'The bill date is in the future.');
    else if (fiscalYear(d) !== fiscalYear(today)) add('date', 'warn', `This bill is from fiscal year ${fiscalYear(d)}. Only this year's bills enter this year's draws.`);
    else add('date', 'ok', `Dated ${f.dateAd}${f.dateBs && f.dateBs !== f.dateAd && /^20[0-9]{2}\/\d{2}\/\d{2}$/.test(f.dateBs) && +f.dateBs.slice(0, 4) > 2050 ? ` (${f.dateBs} BS)` : ''}`);
  }

  if (!f.amount) add('amount', 'fail', 'Billed total missing.');
  else add('amount', 'ok', `Billed total Rs ${f.amount}`);
  if (f.amountRead) add('amountRead', 'warn', `The total looked like Rs ${f.amountRead} but the items add up to Rs ${f.amount}. Check the total.`);

  const items = f.items ?? [];
  const bad = items.filter(i => i.qty && i.rate && !near(r2(i.qty * i.rate), i.amount));
  if (bad.length) add('lines', 'warn', `${bad.length} item line${bad.length > 1 ? 's' : ''} where quantity × rate ≠ amount. One of the prices may be misread.`);
  const itemSum = r2(items.reduce((a, b) => a + b.amount, 0));
  const base = f.subTotal ?? (items.length >= 2 ? itemSum : undefined);
  if (f.subTotal && items.length >= 2)
    add('items', near(itemSum, f.subTotal) ? 'ok' : 'warn', near(itemSum, f.subTotal) ? `Items add up to the sub-total (Rs ${f.subTotal}).` : `Items add up to Rs ${itemSum}, but the sub-total says Rs ${f.subTotal}.`);
  if (f.vat) {
    const taxable = f.taxable ?? (base != null ? r2(base - (f.discount ?? 0)) : undefined);
    if (taxable != null) add('vat', near(r2(taxable * 0.13), f.vat) ? 'ok' : 'warn',
      near(r2(taxable * 0.13), f.vat) ? `VAT is 13% of Rs ${taxable}.` : `VAT Rs ${f.vat} isn't 13% of Rs ${taxable} (expected Rs ${r2(taxable * 0.13)}).`);
  }
  if (f.amount && base != null && (f.vat || f.discount)) {
    const expect = r2((f.taxable ?? r2(base - (f.discount ?? 0))) + (f.vat ?? 0));
    add('total', near(expect, f.amount) ? 'ok' : 'warn', near(expect, f.amount) ? 'Sub-total, discount and VAT add up to the total.' : `Sub-total − discount + VAT = Rs ${expect}, but the total says Rs ${f.amount}.`);
  } else if (f.amount && items.length >= 2 && !f.subTotal)
    add('total', near(itemSum, f.amount) ? 'ok' : 'warn', near(itemSum, f.amount) ? 'Items add up to the total.' : `Items add up to Rs ${itemSum}, but the total says Rs ${f.amount}.`);
  return c;
}

// ---------- IRD eligibility (from the prize.ird.gov.np rules page) ----------
// ASSUMPTION: A20 — excluded bill types as listed on IRD's programme page, matched on the shop name/text.
const EXCLUDED: [RegExp, string][] = [
  [/(telecom|ntc|nepal\s*telecom|ncell|internet|broadband|worldlink|vianet|subisu|classic\s*tech|isp\b)/i, 'Telephone and internet bills are not part of the prize programme.'],
  [/(electricity|nea\b|vidhyut|बिजुली|विद्युत)/i, 'Electricity bills are not part of the prize programme.'],
  [/(airlines?|air\s*ticket|buddha\s*air|yeti|shree\s*airlines|bus\s*ticket|yatayat|यातायात|vehicle|automobiles?|motors\b)/i, 'Transport, vehicle and air-ticket bills are not part of the prize programme.'],
];

export interface Eligibility { ok: boolean; manual: boolean; problems: string[]; notes: string[] }

/**
 * IRD rules as shown on the site: a bill of Rs 100+ from a PAN-registered seller in the current window.
 * Card and QR/wallet payments are entered automatically by IRD; only CASH bills need manual enrolment.
 */
export function checkEligibility(f: BillFields & { text?: string }, min = 100): Eligibility {
  const problems: string[] = [], notes: string[] = [];
  if (!f.pan || !/^\d{9}$/.test(f.pan)) problems.push('The seller PAN must be 9 digits. Bills from sellers without a PAN don\'t count.');
  if (f.amount != null && f.amount <= min) problems.push(`The bill must be more than Rs ${min} (Rs ${min}.00 exactly doesn't count).`);
  const hay = `${f.shop ?? ''} ${f.text ?? ''}`;
  for (const [re, msg] of EXCLUDED) if (re.test(hay)) { problems.push(msg); break; }
  const manual = !f.method || f.method === 'cash' || f.method === 'other';
  if (!manual) notes.push('Card and QR/wallet payments are entered into the draw automatically by IRD. You only need to keep the bill.');
  return { ok: problems.length === 0, manual, problems, notes };
}

/** Nepal fiscal year label for an AD date. ASSUMPTION: A11 — FY starts Shrawan 1 ≈ 17 July. */
export function fiscalYear(ad: string | Date): string {
  const d = typeof ad === 'string' ? new Date(ad + 'T00:00:00') : ad;
  const startBs = d.getMonth() > 6 || (d.getMonth() === 6 && d.getDate() >= 17) ? d.getFullYear() + 57 : d.getFullYear() + 56;
  return `${startBs}/${String((startBs + 1) % 100).padStart(2, '0')}`;
}

/** BS "YYYY/MM/DD" → AD "YYYY-MM-DD", exact (official calendar). Kept under this name for older callers. */
export { bsToAd as approxBsToAd } from './bsdate';
