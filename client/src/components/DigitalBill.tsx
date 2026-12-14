import { useState } from 'react';
import ReceiptCard from './ReceiptCard';
import { METHOD_LABEL, ReceiptImage, drawText } from './ui';
import { fromBillFields, normalizeReceipt, type FullReceipt } from '../lib/receipt';
import type { Entry, Receipt } from '../lib/types';

/** Saved bill → the full receipt shape. The saved fields win over the reader's, since the user confirmed them. */
export function digitalReceipt(r: Receipt, merchantName: string): FullReceipt {
  const base = r.details ? normalizeReceipt(r.details as Partial<FullReceipt>) : fromBillFields({ shop: merchantName, pan: r.sellerPan, billNo: r.billNo, amount: r.amount, dateAd: r.billDate, dateBs: r.billDateBs ?? undefined, method: r.payMethod });
  return {
    ...base,
    seller: { ...base.seller, name: base.seller.name || merchantName, pan: r.sellerPan || base.seller.pan },
    billNumber: r.billNo || base.billNumber, total: r.amount, dateAd: r.billDate || base.dateAd, dateBs: r.billDateBs || base.dateBs,
  };
}

/**
 * The bill as a clean digital record next to its photo: same layout as the scan review, plus the
 * BillBox entry (coupon, draw). "Print / save PDF" prints only this card.
 */
export default function DigitalBill({ receipt, entry, merchantName, className = '' }: { receipt: Receipt; entry: Entry; merchantName: string; className?: string }) {
  const [view, setView] = useState<'digital' | 'photo'>('digital');
  const full = digitalReceipt(receipt, merchantName);
  const print = () => {
    document.body.classList.add('printing-bill');
    const done = () => { document.body.classList.remove('printing-bill'); window.removeEventListener('afterprint', done); };
    window.addEventListener('afterprint', done);
    window.print();
    setTimeout(done, 1000);   // Safari/iOS may not fire afterprint
  };
  return (
    <section className={`space-y-2 ${className}`}>
      <div className="flex items-center justify-between gap-2 print:hidden">
        <div role="tablist" className="flex rounded-xl bg-line-soft p-1 text-sm font-bold">
          {(['digital', 'photo'] as const).map(v => (
            <button key={v} role="tab" aria-selected={view === v} onClick={() => setView(v)}
              className={`rounded-lg px-3 py-1.5 ${view === v ? 'bg-card shadow-sm' : 'text-mut'}`}>{v === 'digital' ? 'Digital bill' : 'Photo'}</button>
          ))}
        </div>
        {view === 'digital' && <button className="text-sm font-bold text-acc" onClick={print}>Print / save PDF</button>}
      </div>
      {view === 'photo' ? <ReceiptImage id={receipt.id} zoom /> : (
        <div className="print-bill">
          <ReceiptCard r={full} status="Saved" stub={{
            coupon: entry.ticketNo,
            state: entry.status === 'NeedsRegistration' ? 'Not registered on IRD yet'
              : entry.status === 'NotEligible' ? 'Not eligible for the draw'
              : receipt.payMethod !== 'cash' ? 'Entered automatically · coupon in your wallet or bank app'
              : 'No coupon yet',
            drawNote: entry.status === 'NotEligible' ? null : drawText(entry),
            paidBy: METHOD_LABEL[receipt.payMethod] ?? receipt.payMethod,
          }} />
          {!receipt.keptOriginal && <p className="mt-2 text-sm text-warn print:hidden">You didn't keep the paper bill. IRD asks for the original if you win.</p>}
        </div>
      )}
    </section>
  );
}
