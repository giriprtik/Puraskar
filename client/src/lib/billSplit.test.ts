import { describe, expect, it } from 'vitest';
import { splitBills, type Line } from './billSplit';
import { parseBill } from './parse';

const lines = (text: string, page = 1, from = 0): Line[] => text.trim().split('\n').map((t, i) => ({ text: t.trim(), top: (from + i) * 20, bottom: (from + i) * 20 + 16, page }));
const A = `HIMALAYAN MART
VAT No: 302114589
Invoice No: HM-1 Date: 2026-12-09
Milk 2 60.00 120.00
Sub Total 120.00
Grand Total 120.00
Payment: Cash
Thank you`;
const B = `SAATHI PHARMACY
PAN: 301887264
Bill No: SP-77 Date: 2026-12-08
Medicine 1 450.00 450.00
Total 450.00`;
const C = `LAKESIDE CAFE
PAN 602551903
Invoice # LC/9
Dated: 2026-12-07
Tea 2 60.00 120.00
Net Amount 120.00`;

describe('splitBills', () => {
  it('keeps a single bill whole', () => expect(splitBills(lines(A))).toHaveLength(1));
  it('splits three bills on one page, tails stay with their bill', () => {
    const all = [...lines(A), ...lines(B, 1, 20), ...lines(C, 1, 40)];
    const chunks = splitBills(all);
    expect(chunks).toHaveLength(3);
    const parsed = chunks.map(c => parseBill(c.lines.map(l => l.text).join('\n')));
    expect(parsed.map(p => [p.billNo, p.pan, p.amount])).toEqual([['HM-1', '302114589', 120], ['SP-77', '301887264', 450], ['LC/9', '602551903', 120]]);
    expect(chunks[0].lines.at(-1)!.text).toBe('Thank you');
    expect(chunks[1].lines[0].text).toBe('SAATHI PHARMACY');
  });
  it('splits one bill per page', () => {
    expect(splitBills([...lines(A, 1), ...lines(B, 2), ...lines(C, 3)])).toHaveLength(3);
  });
  it('keeps a two-page invoice together', () => {
    const p1 = lines(`BIG STORE\nVAT No: 609114527\nInvoice No: BS-5 Date: 2026-12-01\nItem A 1 100.00 100.00`, 1);
    const p2 = lines(`Item B 1 200.00 200.00\nGrand Total 300.00`, 2);
    expect(splitBills([...p1, ...p2])).toHaveLength(1);
  });
});
