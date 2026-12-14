import './receipt.css';
import { DOC_TYPES, shopName, type FullReceipt, type ScanStatus } from '../lib/receipt';
import { rupeesInWords } from '../lib/words';

const money = (v?: number | null) => (typeof v === 'number' ? v.toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) : '');
const DOC_NE: Record<string, string> = { tax_invoice: 'कर बीजक', abbreviated_tax_invoice: 'संक्षिप्त कर बीजक', cash_memo: 'नगद रसिद', hotel_bill: 'होटल बिल', restaurant_bill: 'रेस्टुरेन्ट बिल', estimate: 'अनुमान', guarantee_card: 'ग्यारेन्टी कार्ड' };
const STATUS_LABEL: Record<string, string> = { Verified: 'Verified', NeedsReview: 'Needs review', Rejected: 'Rejected', Saved: 'Saved' };

/** IRD entry shown on the card as a tear-off coupon stub. */
export interface CouponStub { coupon?: string | null; state: string; drawNote?: string | null; paidBy?: string | null }

/** Shop initials for the monogram: "Hari Kirana Pasal" → "HK", "हरि किराना" → "ह". */
function initials(r: FullReceipt) {
  const en = (r.seller.name || '').replace(/[^A-Za-z\s]/g, ' ').trim().split(/\s+/).filter(w => w.length > 1 && !/^(pvt|ltd|and|the|of)$/i.test(w));
  if (en.length) return en.slice(0, 2).map(w => w[0].toUpperCase()).join('');
  return (r.seller.nameNative || shopName(r) || 'B').trim().charAt(0);
}
/** A stable colour per seller (from the PAN), so the same shop always looks the same. */
function hue(seed: string) { let h = 0; for (const c of seed) h = (h * 31 + c.charCodeAt(0)) % 360; return h; }

/**
 * Digital copy of a bill: an e-invoice drawn from the confirmed fields. It always says DIGITAL COPY:
 * a record of what was read, not a replacement for the paper bill IRD asks for.
 */
export default function ReceiptCard({ r, status, edited, stub }: { r: FullReceipt; status?: ScanStatus | 'Saved'; edited?: string[]; stub?: CouponStub }) {
  const docKey = r.documentType ?? '';
  const docLabel = DOC_TYPES.find(d => d[0] === docKey)?.[1] ?? 'Bill';
  const pan = (r.seller.pan ?? '').replace(/\D/g, '');
  const extras = Object.entries(r.extraFields ?? {}).filter(([k, v]) => k && v);
  const name = r.seller.nameNative || shopName(r) || 'Bill';
  const english = r.seller.nameNative && r.seller.name && r.seller.name !== r.seller.nameNative ? r.seller.name : null;
  const taxable = r.vat ? (r.subtotal ?? 0) - Math.abs(r.discount ?? 0) : null;
  const lines: [string, number | null | undefined, string?][] = [
    ['Subtotal', r.subtotal],
    ['Discount', r.discount ? -Math.abs(r.discount) : null],
    ['Service charge', r.serviceCharge],
    ['Taxable amount', taxable && taxable > 0 && taxable !== r.subtotal ? taxable : null],
    ['VAT 13%', r.vat],
    ['Advance paid', r.advance ? -Math.abs(r.advance) : null],
  ];
  const shown = lines.filter(([, v]) => typeof v === 'number' && v !== 0);
  const h = hue(pan || name);

  return (
    <article className="inv" aria-label="Digital copy of the bill" style={{ '--inv-brand': `hsl(${h} 42% 32%)`, '--inv-brand-soft': `hsl(${h} 45% 96%)` } as React.CSSProperties}>
      <header className="inv-head">
        <div className="inv-brand">
          <div className="inv-mono" aria-hidden>{initials(r)}</div>
          <div className="inv-shop">
            <h2>{name}</h2>
            {english && <p className="inv-shop-en">{english}</p>}
            {(r.seller.address || r.seller.phones.length > 0) && (
              <p className="inv-contact">{[r.seller.address, ...r.seller.phones].filter(Boolean).join(' · ')}</p>
            )}
          </div>
        </div>
        <div className="inv-doc">
          <span className="inv-doc-type">{docLabel}</span>
          {DOC_NE[docKey] && <span className="inv-doc-ne">{DOC_NE[docKey]}</span>}
        </div>
      </header>

      <dl className="inv-meta">
        <div><dt>Bill no.</dt><dd className="inv-strong">{r.billNumber || '—'}</dd></div>
        <div><dt>Date</dt><dd><span className="inv-strong">{r.dateBs ? `${r.dateBs} BS` : r.dateAd || '—'}</span>{r.dateBs && r.dateAd && <small>{r.dateAd} AD</small>}</dd></div>
        <div><dt>Seller PAN / VAT</dt><dd className="inv-pan">{pan ? pan.replace(/(\d{3})(?=\d)/g, '$1 ') : '—'}</dd></div>
        {stub?.paidBy && <div><dt>Paid by</dt><dd className="inv-strong">{stub.paidBy}</dd></div>}
        {extras.map(([k, v]) => <div key={k}><dt>{k}</dt><dd>{v}</dd></div>)}
      </dl>

      <div className="inv-items-wrap">
        <table className="inv-items">
          <thead><tr><th className="c-sn">#</th><th>Item</th><th className="c-qty">Qty</th><th className="c-num">Rate</th><th className="c-num">Amount</th></tr></thead>
          <tbody>
            {r.lineItems.length ? r.lineItems.map((it, i) => {
              const qty = it.quantityRaw ?? (it.quantity != null ? `${it.quantity}${it.unit ? ` ${it.unit}` : ''}` : '');
              return (
                <tr key={i}>
                  <td className="c-sn">{i + 1}</td>
                  <td><span className="inv-item">{it.description || 'Item'}</span>
                    {(qty || it.rate != null) && <span className="inv-item-sub">{qty}{qty && it.rate != null ? ' × ' : ''}{it.rate != null ? money(it.rate) : ''}</span>}</td>
                  <td className="c-qty">{qty}</td><td className="c-num">{money(it.rate)}</td><td className="c-num inv-strong">{money(it.amount)}</td>
                </tr>
              );
            }) : <tr><td colSpan={5} className="inv-empty">Items weren't listed separately on this bill.</td></tr>}
          </tbody>
        </table>
      </div>

      <section className="inv-sum">
        <div className="inv-words">
          {typeof r.total === 'number' && <><span className="inv-label">Amount in words</span><p>{rupeesInWords(r.total)}</p></>}
          {r.warrantyMonths ? <p className="inv-warranty">Warranty: {r.warrantyMonths} months</p> : null}
        </div>
        <dl className="inv-totals">
          {shown.map(([label, v]) => <div key={label}><dt>{label}</dt><dd>{money(v)}</dd></div>)}
          <div className="inv-grand"><dt>Grand total</dt><dd><small>Rs</small> {money(r.total) || '—'}</dd></div>
        </dl>
      </section>

      {stub && (
        <section className="inv-stub" aria-label="IRD prize draw">
          <div>
            <span className="inv-label">IRD prize draw · coupon</span>
            <p className={`inv-coupon ${stub.coupon ? '' : 'is-empty'}`}>{stub.coupon ? stub.coupon.replace(/(\d{4})(?=\d)/g, '$1 ') : stub.state}</p>
          </div>
          {stub.drawNote && <p className="inv-stub-note">{stub.drawNote}</p>}
        </section>
      )}

      <footer className={`inv-foot is-${(status ?? 'Saved').toLowerCase()}`}>
        <span className="inv-stamp">Digital copy{status ? ` · ${STATUS_LABEL[status] ?? status}` : ''}</span>
        <span>Made by BillBox from a photo of the bill. Keep the paper bill: IRD asks for it if you win.</span>
        {edited && edited.length > 0 && <span className="inv-edited">Typed by hand: {edited.join(', ')}</span>}
      </footer>
    </article>
  );
}
