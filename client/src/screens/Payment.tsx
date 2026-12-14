import { useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';
import { scheduleReminders } from '../lib/notify';
import { store } from '../lib/store';
import type { FeedItem, Payment as P } from '../lib/types';
import { CopyRow, Header, StatusPill, drawText, rs, useToast } from '../components/ui';

const GW_NAME: Record<string, string> = { esewa: 'eSewa', khalti: 'Khalti' };

/** One payment after the gateway: waiting, paid (with what the gateway reported), or not completed. */
export default function Payment() {
  const { id = '' } = useParams(); const nav = useNavigate(); const toast = useToast();
  const [busy, setBusy] = useState(false);
  const q = useQuery({
    queryKey: ['payment', id],
    queryFn: async () => {
      let p = await api<P>(`/api/payments/${encodeURIComponent(id)}`);
      if (p.status === 'Initiated') p = await api<P>(`/api/payments/${encodeURIComponent(id)}/verify`, { method: 'POST' }).catch(() => p);
      return p;
    },
    refetchInterval: d => (d.state.data?.status === 'Initiated' ? 4000 : false),
  });
  const p = q.data;
  const feed = useQuery({ queryKey: ['feed'], queryFn: () => api<FeedItem[]>('/api/feed'), enabled: p?.status === 'Completed' });
  const item = feed.data?.find(i => i.kind === 'payment' && i.id === id);

  useEffect(() => {
    if (p && p.status !== 'Initiated') store.set('bb-pending-pay', null);
    if (p?.status === 'Completed' && item?.billState === 'pending') scheduleReminders(id);
  }, [p, item, id]);

  const recheck = async () => {
    setBusy(true);
    try { await api(`/api/payments/${encodeURIComponent(id)}/verify`, { method: 'POST' }); await q.refetch(); toast('Checked'); }
    catch (x) { toast((x as Error).message); } finally { setBusy(false); }
  };

  if (q.isLoading) return <><Header title="Payment" back={() => nav('/pay')} /><p className="px-4 text-mut">Checking the payment…</p></>;
  if (!p) return <><Header title="Payment" back={() => nav('/pay')} /><p className="px-4 text-warn">{(q.error as Error)?.message ?? 'Payment not found.'}</p></>;
  const g = p.gateway, name = GW_NAME[g?.name ?? ''] ?? 'the payment provider';

  return (
    <>
      <Header title={p.status === 'Completed' ? 'Payment complete' : p.status === 'Failed' ? 'Payment not completed' : `Waiting for ${name}`} back={() => nav('/')} />
      <div className="space-y-4 px-4 pb-6 lg:max-w-2xl">
        <div className="card text-center">
          <div className={`mx-auto mb-2 grid size-16 place-items-center rounded-full text-3xl ${p.status === 'Completed' ? 'bg-okbg text-ok' : p.status === 'Failed' ? 'bg-warnbg text-acc' : 'bg-paper text-mut'}`} aria-hidden>
            {p.status === 'Completed' ? '✓' : p.status === 'Failed' ? '✕' : '…'}
          </div>
          <p className="mono text-3xl font-extrabold">{rs(p.amount)}</p>
          <p className="text-mut">to <b className="text-ink">{p.merchantName}</b> · {name}</p>
        </div>

        {p.status === 'Initiated' && (
          <section className="card space-y-2">
            <p>Finish paying on {name}'s page. This screen updates as soon as {name} confirms.</p>
            <button className="btn btn-alt" disabled={busy} onClick={recheck}>Check with {name} now</button>
          </section>
        )}

        {g && p.status !== 'Initiated' && (
          <section className="card !py-1">
            <div className="flex items-center justify-between gap-2 pt-2"><b>What {name} reported</b>
              {p.status === 'Completed' ? <span className="pill bg-okbg text-ok">✓ Verified</span> : <span className="pill bg-warnbg text-warn">{g.status ?? 'Not checked'}</span>}</div>
            <CopyRow label="Reference" value={g.refId} />
            {g.transactionCode && g.transactionCode !== g.refId && <CopyRow label="Transaction code" value={g.transactionCode} />}
            <CopyRow label="BillBox ID" value={p.transactionUuid} />
            <CopyRow label="Checked" value={g.checkedAt ? new Date(g.checkedAt).toLocaleString() : null} />
          </section>
        )}

        {p.status === 'Completed' && item && (
          <>
            {item.entry && (
              <section className="card space-y-1">
                <div className="flex items-center justify-between gap-2"><b>IRD prize draw</b><StatusPill s={item.entry.status} /></div>
                <p className="text-sm text-mut">{item.entry.status === 'NotEligible'
                  ? 'Payments of Rs 100 or less don\'t enter the draw.'
                  : <>IRD enters this electronic payment automatically. {drawText(item.entry)}. {name} doesn't send the IRD coupon number; your {name} reference above is saved as proof.</>}</p>
              </section>
            )}
            {item.billState === 'pending' ? (
              <>
                <p className="text-sm text-mut">IRD asks for the original paper bill if you win. Get it from the shop now.</p>
                <Link to={`/scan/${id}`} className="btn btn-acc">Scan the bill now</Link>
                <Link to="/" className="btn btn-alt">Later (we'll remind you)</Link>
              </>
            ) : <Link to={item.entry ? `/entry/${item.entry.id}` : '/'} className="btn">Open the bill</Link>}
          </>
        )}

        {p.status === 'Failed' && (
          <>
            <p className="card">{g?.status === 'AMOUNT_MISMATCH' ? `${name} reported a different amount, so the payment wasn't accepted. Contact ${name} support with the reference above.` : 'The payment was cancelled or declined. No money was taken.'}</p>
            <Link to="/pay" className="btn btn-acc">Try again</Link>
          </>
        )}
      </div>
    </>
  );
}
