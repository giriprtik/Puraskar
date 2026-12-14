import { describe, expect, it } from 'vitest';
import { checkEligibility, fiscalYear, parseBill } from './parse';

const cases: Record<string, [string, object]> = {
  english_vat: [`ANNAPURNA KIRANA PASAL
Baluwatar, Kathmandu
VAT No: 609114527
TAX INVOICE
Invoice No: INV-2207      Date: 2026-12-06
Buyer's PAN: 123456789
Rice 5kg        1    900.00
Oil 1L          1    350.00
Sub Total            1,250.00
VAT 13%                162.50
Grand Total     Rs  1,412.50
Payment: Cash`, { pan: '609114527', billNo: 'INV-2207', dateAd: '2026-12-06', amount: 1412.5, method: 'cash', shop: 'ANNAPURNA KIRANA PASAL' }],
  nepali_bs: [`श्री गणेश स्टोर्स
पान नं: ६०२५५१९०३
बिल नं: १२३४
मिति: २०८३/०८/२०
जम्मा रकम: रु १,२००.००
नगद`, { pan: '602551903', billNo: '1234', dateBs: '2083/08/20', amount: 1200, method: 'cash', shop: 'श्री गणेश स्टोर्स' }],
  ocr_noise: [`LAKESIDE BAKERY & CAFE
Lakeside-6, Pokhara
PAN 6O2 551 9O3
Bill No. B-0091
Date 06/12/2026
Total Qty 3
Net Amount 640
Paid by Fonepay QR`, { pan: '602551903', billNo: 'B-0091', dateAd: '2026-12-06', amount: 640, method: 'qr', shop: 'LAKESIDE BAKERY & CAFE' }],
  pan_next_line: [`HIMALI COFFEE HOUSE
PAN No.
601238845
Invoice # 77/083
Dated: 2083-08-20
Total : 385.00
Card`, { pan: '601238845', billNo: '77/083', dateBs: '2083/08/20', amount: 385, method: 'card', shop: 'HIMALI COFFEE HOUSE' }],
  seller_label_nepali: [`विक्रेताको प्यान: ६०९११४५२७
क्रेताको प्यान: १२३४५६७८९
बिल नं: 55
जम्मा: 250`, { pan: '609114527', billNo: '55', amount: 250 }],
};

describe('parseBill', () => {
  for (const [name, [text, want]] of Object.entries(cases))
    it(name, () => expect(parseBill(text)).toMatchObject(want));
});

describe('checkEligibility', () => {
  it('cash bill needs manual enrolment', () => expect(checkEligibility({ pan: '609114527', amount: 500, method: 'cash' })).toMatchObject({ ok: true, manual: true }));
  it('card bill is automatic', () => expect(checkEligibility({ pan: '609114527', amount: 500, method: 'card' })).toMatchObject({ ok: true, manual: false }));
  it('rejects small bills and missing PAN', () => expect(checkEligibility({ amount: 50 }).problems).toHaveLength(2));
  it('rejects internet bills', () => expect(checkEligibility({ pan: '609114527', amount: 1500, shop: 'WorldLink Communications' }).ok).toBe(false));
});

describe('fiscalYear', () => {
  it('before Shrawan', () => expect(fiscalYear('2026-07-10')).toBe('2082/83'));
  it('after Shrawan', () => expect(fiscalYear('2026-12-06')).toBe('2083/84'));
});

import { approxBsToAd } from './parse';
describe('approxBsToAd', () => {
  // 2083/08/20 BS is 6 Dec 2026 AD.
  it('is within two days', () => {
    const d = new Date(approxBsToAd('2083/08/20') + 'T00:00:00Z').getTime();
    expect(Math.abs(d - Date.UTC(2026, 11, 6)) / 86400000).toBeLessThanOrEqual(2);
  });
});

import { crossCheck } from './parse';
const ENG = cases.english_vat[0];
describe('PAN and VAT', () => {
  it('uses the VAT number when there is no PAN label', () =>
    expect(parseBill('HOTEL X\nVAT Reg No: 301887264\nBill No: 9\nDate: 2026-12-01\nTotal 500.00')).toMatchObject({ pan: '301887264', vatPrinted: '301887264' }));
  it('reads both and checks they match', () => {
    const f = parseBill('SHOP\nPAN: 609114527\nVAT No: 609114527\nBill No 4\nDate 2026-12-01\nTotal 300.00');
    expect(f).toMatchObject({ pan: '609114527', panPrinted: '609114527', vatPrinted: '609114527' });
    expect(crossCheck(f, new Date('2026-12-06')).find(c => c.id === 'panvat')?.state).toBe('ok');
  });
  it('flags different PAN and VAT numbers', () => {
    const f = parseBill('SHOP\nPAN: 609114527\nVAT No: 609114528\nBill No 4\nDate 2026-12-01\nTotal 300.00');
    expect(crossCheck(f, new Date('2026-12-06')).find(c => c.id === 'panvat')?.state).toBe('fail');
  });
  it('reads a Nepali VAT label', () =>
    expect(parseBill('पसल\nभ्याट नं: ६०९११४५२७\nबिल नं: ७\nजम्मा: ४००').pan).toBe('609114527'));
  it("ignores the buyer's PAN", () =>
    expect(parseBill("SHOP\nBuyer's PAN: 123456789\nVAT No: 609114527\nTotal 200.00").pan).toBe('609114527'));
});

describe('crossCheck', () => {
  const today = new Date('2026-12-06');
  it('passes a consistent VAT bill', () => {
    const f = parseBill(ENG);
    expect(f).toMatchObject({ subTotal: 1250, vat: 162.5, amount: 1412.5 });
    const checks = crossCheck(f, today);
    expect(checks.filter(c => c.state !== 'ok')).toEqual([]);
    expect(checks.map(c => c.id)).toEqual(expect.arrayContaining(['items', 'vat', 'total']));
  });
  it('catches a wrong VAT amount', () => {
    const f = parseBill(ENG.replace('162.50', '152.50'));
    expect(crossCheck(f, today).find(c => c.id === 'vat')?.state).toBe('warn');
  });
  it('catches quantity × rate mismatches', () => {
    const f = parseBill('SHOP\nVAT No: 609114527\nBill No: 1\nDate: 2026-12-01\nSoap 2 45.00 90.00\nMilk 3 50.00 160.00\nTotal 250.00');
    expect(crossCheck(f, today).find(c => c.id === 'lines')?.state).toBe('warn');
  });
  it('fails when IRD fields are missing', () => {
    const ids = crossCheck(parseBill('random text'), today).filter(c => c.state === 'fail').map(c => c.id);
    expect(ids).toEqual(expect.arrayContaining(['billNo', 'pan', 'date', 'amount']));
  });
  it('handles discount', () => {
    const f = parseBill('SHOP\nPAN 609114527\nBill No 2\nDate 2026-12-01\nTea 1 500.00 500.00\nCake 1 500.00 500.00\nSub Total 1000.00\nDiscount 100.00\nTaxable Amount 900.00\nVAT 13% 117.00\nGrand Total 1017.00');
    expect(crossCheck(f, today).filter(c => c.state !== 'ok')).toEqual([]);
  });
});

import { mergeAi } from './ocr';
describe('mergeAi', () => {
  it('prefers well-formed AI fields and keeps parser gaps', () => {
    const f = mergeAi({ billNo: 'X1', amount: 99 }, { panPrinted: '६०९११४५२७'.replace(/[०-९]/g, c => String('०१२३४५६७८९'.indexOf(c))), total: 1200, dateBs: '2083/08/20', billNo: null });
    expect(f).toMatchObject({ billNo: 'X1', pan: '609114527', amount: 1200, dateBs: '2083/08/20' });
  });
  it('ignores a malformed PAN', () => expect(mergeAi({ pan: '609114527' }, { panPrinted: '12345' }).pan).toBe('609114527'));
});
