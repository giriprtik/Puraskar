/**
 * Splits the text of a PDF (or one page of it) that holds several bills into one chunk per bill.
 * A bill starts at its header (shop name, PAN/VAT…) and ends after its grand total plus the lines that
 * belong to the total ("Payment: Cash", "Thank you"…). Pure, so it's unit-tested.
 */
import { parseBill } from './parse';

export interface Line { text: string; top: number; bottom: number; page: number; left?: number; right?: number }
export interface Chunk { lines: Line[] }

const INVOICE = /(?:invoice|inv|bill|बिल|बीजक|इनभ्वाइस)\s*(?:no|num|number|#|नं|नम्बर|संख्या)\.?\s*[:\-.#]?\s*[A-Za-z0-9]/i;
const GRAND_TOTAL = /(grand\s*total|net\s*payable|amount\s*payable|total\s*payable|net\s*total|net\s*amount|total\s*amount|bill\s*amount|कुल\s*जम्मा|जम्मा\s*रकम|^\s*total\b|^\s*जम्मा)/i;
const NOT_TOTAL = /(sub\s*-?\s*total|उप\s*-?\s*जम्मा|total\s*(qty|quantity|items?)|discount|छुट|taxable|tender|change)/i;
const TAIL = /(payment|paid|cash|card|qr|fonepay|esewa|khalti|thank|visit|again|signature|authori[sz]ed|in\s*words|e\.?\s*&\s*o\.?\s*e|धन्यवाद|नगद)/i;

/**
 * One chunk per bill. Pages without a bill number of their own are treated as the continuation of the previous
 * bill (a long invoice over two pages).
 */
export function splitBills(lines: Line[]): Chunk[] {
  const inv = lines.map((l, i) => (INVOICE.test(l.text) ? i : -1)).filter(i => i >= 0);
  if (inv.length <= 1) return [{ lines }];
  const totals = lines.map((l, i) => (GRAND_TOTAL.test(l.text) && !NOT_TOTAL.test(l.text) && /\d/.test(l.text) ? i : -1)).filter(i => i >= 0);

  // Where each bill after the first begins: just after the previous bill's total and its tail lines,
  // or, when there's no total between them, at the first line of the bill's page.
  const starts = [0];
  for (let k = 1; k < inv.length; k++) {
    const prevTotal = [...totals].reverse().find(t => t < inv[k] && t > inv[k - 1]);
    let s: number;
    if (prevTotal !== undefined) {
      s = prevTotal + 1;
      while (s < inv[k] && TAIL.test(lines[s].text) && !INVOICE.test(lines[s].text)) s++;
    } else if (lines[inv[k]].page !== lines[inv[k - 1]].page) {
      s = lines.findIndex(l => l.page === lines[inv[k]].page);
    } else continue;   // two bill numbers with no total between them: same bill (e.g. "Bill No" and "Ref Bill No")
    if (s > starts[starts.length - 1]) starts.push(s);
  }
  const chunks = starts.map((s, i) => ({ lines: lines.slice(s, starts[i + 1] ?? lines.length) }));
  // Only split if every chunk looks like a bill on its own (has a bill number and an amount).
  const ok = chunks.every(c => { const f = parseBill(c.lines.map(l => l.text).join('\n')); return !!f.billNo && !!f.amount; });
  return ok ? chunks : [{ lines }];
}
