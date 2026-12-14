import { useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { cached, post } from '../lib/api';
import { fiscalYear } from '../lib/parse';
import type { FeedItem } from '../lib/types';
import { CopyRow, Header, METHOD_LABEL, StatusPill, drawText, rs, useToast } from '../components/ui';
import DigitalBill from '../components/DigitalBill';
import RulesCheck from '../components/RulesCheck';

export default function Entry() {
  const { id } = useParams(); const nav = useNavigate();
  const feed = useQuery({ queryKey: ['feed'], queryFn: () => cached<FeedItem[]>('/api/feed') });

  const item = feed.data?.find(i => i.entry?.id === id);
  if (feed.isLoading) return <Header title="Bill" back={() => nav(-1)} />;
  if (!item?.entry) return <><Header title="Bill" back={() => nav('/')} /><p className="px-4 text-mut">This bill was not found.</p></>;
  const e = item.entry, r = item.receipt;

  return (
    <>
      <Header title={item.merchantName} back={() => nav('/')} />
      <div className="px-4 pb-6 lg:grid lg:grid-cols-[minmax(0,6fr)_minmax(0,5fr)] lg:items-start lg:gap-8">
      <div className="min-w-0 space-y-4">
        <div className="flex items-center justify-between gap-2">
          <p className="mono min-w-0 text-2xl font-extrabold">{rs(item.amount)}</p>
          <StatusPill s={e.status} />
        </div>

        {e.ticketNo && (
          <section className="card text-center">
            <p className="text-sm font-bold text-mut">Prize coupon</p>
            <p className="mono mt-1 text-xl font-extrabold tracking-wider sm:text-2xl">{e.ticketNo.replace(/(\d{4})(?=\d)/g, '$1 ')}</p>
            <p className="mt-1 text-xs text-mut">{drawText(e)} · FY {fiscalYear(e.purchaseDate)}</p>
          </section>
        )}

        {e.status === 'NeedsRegistration' && (
          <section className="card space-y-3 border-warn/40">
            <div>
              <h2 className="font-bold">Enrol this cash bill on IRD</h2>
              <p className="mt-1 text-sm text-mut">Cash bills only enter the draw once they're registered on prize.ird.gov.np. BillBox fills the form for you inside the app.</p>
            </div>
            <button className="btn btn-acc" onClick={() => nav(`/entry/${e.id}/ird`)}>Enrol on IRD</button>
          </section>
        )}

        {r && <RulesCheck entryId={e.id} version={`${e.status}-${e.ticketNo ?? ''}-${r.billNo}-${r.amount}-${r.billDate}-${r.sellerPan}`} />}

        {e.gatewayRef && (
          <section className="card space-y-1">
            <div className="flex items-center justify-between gap-2"><b>{e.gatewayName === 'khalti' ? 'Khalti' : 'eSewa'} payment</b><span className="pill bg-okbg text-ok">✓ Verified</span></div>
            <CopyRow label="Reference" value={e.gatewayRef} />
            <p className="text-xs text-mut">IRD enters electronic payments into the draw automatically. The payment provider doesn't send the IRD coupon number, so this reference is your proof.</p>
            {!e.ticketNo && e.status === 'Entered' && <CouponAdd entryId={e.id} />}
          </section>
        )}

        {r && (
          <section className="card !py-1">
            <div className="flex items-center justify-between pt-2"><h2 className="text-sm font-bold">Bill details</h2>
              <button className="text-sm font-bold text-acc" onClick={() => nav(`/entry/${e.id}/edit`)}>Edit</button></div>
            <CopyRow label="Bill no." value={r.billNo} />
            <CopyRow label="Seller PAN" value={r.sellerPan} />
            <CopyRow label="Bill date" value={r.billDate} />
            <CopyRow label="Nepali date" value={r.billDateBs} />
            <CopyRow label="Billed total" value={rs(r.amount)} />
            <CopyRow label="Paid by" value={METHOD_LABEL[r.payMethod] ?? r.payMethod} />
          </section>
        )}

        {!r && item.kind === 'payment' && item.billState === 'pending' && <button className="btn btn-acc" onClick={() => nav(`/scan/${item.id}`)}>Scan the bill</button>}
        {r && !r.keptOriginal && <p className="text-sm text-warn">You didn't keep the paper bill. If you win, IRD may ask for it.</p>}
      </div>
      {r && <DigitalBill receipt={r} entry={e} merchantName={item.merchantName} className="mt-4 lg:sticky lg:top-28 lg:mt-0" />}
      </div>
    </>
  );
}

/** Adds an IRD coupon number the user found elsewhere (e.g. for an automatic eSewa entry). */
function CouponAdd({ entryId }: { entryId: string }) {
  const qc = useQueryClient(), toast = useToast();
  const [c, setC] = useState(''); const [busy, setBusy] = useState(false);
  return (
    <form className="flex gap-2 pt-1" onSubmit={async ev => {
      ev.preventDefault(); setBusy(true);
      try { await post(`/api/entries/${entryId}/coupon`, { couponNo: c, source: 'manual' }); await qc.invalidateQueries({ queryKey: ['feed'] }); toast('Coupon saved'); }
      catch (x) { toast((x as Error).message); } finally { setBusy(false); }
    }}>
      <input className="field mono min-w-0" inputMode="numeric" maxLength={12} placeholder="Add IRD coupon (12 digits)" aria-label="IRD coupon number"
        value={c} onChange={ev => setC(ev.target.value.replace(/\D/g, ''))} />
      <button className="btn btn-alt !w-auto shrink-0 px-4" disabled={busy || c.length !== 12}>Save</button>
    </form>
  );
}
