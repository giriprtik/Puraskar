import { useEffect, useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { cached, post } from '../lib/api';
import { IRD_URL, openIrdAssist, type IrdValues } from '../lib/ird';
import { adToBs } from '../lib/bsdate';
import { DESKTOP, NATIVE, hasIrdHelper } from '../lib/platform';
import type { FeedItem, User } from '../lib/types';
import { CopyRow, Field, Header, drawPassed, drawText, rs, useToast } from '../components/ui';

/**
 * Last step before IRD: the user confirms the bill and payer details that will be filled in, then BillBox opens
 * prize.ird.gov.np inside the app, fills it, waits for the user to pass IRD's human check and tap
 * "Generate prize coupon", saves the 12-digit coupon and brings them back here.
 */
export default function IrdConfirm() {
  const { id } = useParams(); const nav = useNavigate(); const qc = useQueryClient(); const toast = useToast();
  const feed = useQuery({ queryKey: ['feed'], queryFn: () => cached<FeedItem[]>('/api/feed') });
  const me = useQuery({ queryKey: ['me'], queryFn: () => cached<User>('/api/me') });
  const [name, setName] = useState(''); const [address, setAddress] = useState(''); const [mobile, setMobile] = useState('');
  const [state, setState] = useState<'confirm' | 'open' | 'closed' | 'done'>('confirm');
  const [saved, setSaved] = useState('');
  const [coupon, setCoupon] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => { if (me.data) { setName(n => n || me.data.name || ''); setAddress(a => a || me.data.address || ''); setMobile(m => m || me.data.phone); } }, [me.data]);

  const item = feed.data?.find(i => i.entry?.id === id);
  if (feed.isLoading || me.isLoading) return <Header title="Enrol on IRD" back={() => nav(-1)} />;
  if (!item?.entry || !item.receipt) return <><Header title="Enrol on IRD" back={() => nav('/')} /><p className="px-4 text-mut">This bill was not found.</p></>;
  const e = item.entry, r = item.receipt;
  if (state === 'done') return (
    <>
      <Header title="Enrolled" back={() => nav(`/entry/${id}`, { replace: true })} />
      <div className="space-y-4 px-4 pb-6 lg:max-w-xl">
        <Steps at={3} />
        <section className="card text-center">
          <div className="mx-auto mb-2 grid size-16 place-items-center rounded-full bg-okbg text-3xl text-ok" aria-hidden>✓</div>
          <p className="text-sm font-bold text-mut">Your IRD prize coupon</p>
          <p className="mono mt-1 text-2xl font-extrabold tracking-wider">{saved.replace(/(\d{4})(?=\d)/g, '$1 ')}</p>
          <p className="mt-2 text-sm text-mut">Saved in BillBox. {drawText(e)}. Keep the paper bill: you'll need it if you win.</p>
        </section>
        <button className="btn btn-acc" onClick={() => nav(`/entry/${id}`, { replace: true })}>Done</button>
        <button className="btn btn-alt" onClick={() => nav('/add')}>Scan another bill</button>
      </div>
    </>
  );

  if (e.status !== 'NeedsRegistration') return (
    <><Header title="Enrol on IRD" back={() => nav(`/entry/${id}`)} />
      <div className="space-y-3 px-4"><p className="card">{e.ticketNo ? <>Already enrolled. Coupon <b className="mono">{e.ticketNo}</b>.</> : 'This bill doesn\'t need enrolling: IRD enters card and QR payments automatically.'}</p>
        <button className="btn" onClick={() => nav(`/entry/${id}`)}>Open the bill</button></div></>
  );

  const saveCoupon = async (c: string, source: 'ird-autofill' | 'manual') => {
    await post(`/api/entries/${e.id}/coupon`, { couponNo: c, source });
    setSaved(c);
    await qc.invalidateQueries({ queryKey: ['feed'] });
  };

  const valid = name.trim().length >= 3 && address.trim().length >= 3 && /^9[678]\d{8}$/.test(mobile);
  const go = async (ev: React.FormEvent) => {
    ev.preventDefault(); if (!valid) return;
    setBusy(true);
    try {
      if (name.trim() !== (me.data?.name ?? '') || address.trim() !== (me.data?.address ?? '')) {
        await post('/api/me', { name: name.trim(), address: address.trim() }, 'PUT'); qc.invalidateQueries({ queryKey: ['me'] });
      }
      const values: IrdValues = { billNo: r.billNo, pan: r.sellerPan, amount: r.amount, date: r.billDate, dateBs: r.billDateBs || adToBs(r.billDate), name: name.trim(), mobile, address: address.trim(), payType: 'cash' };
      setState('open');
      const res = await openIrdAssist(values, c => saveCoupon(c, 'ird-autofill'));
      if (res === 'coupon') { setState('done'); return; }
      if (res === 'unavailable') window.open(IRD_URL, '_blank', 'noopener');
      setState('closed');
    } catch (x) { toast((x as Error).message); setState('closed'); } finally { setBusy(false); }
  };
  const manual = async (ev: React.FormEvent) => {
    ev.preventDefault(); setBusy(true);
    try { await saveCoupon(coupon, 'manual'); setState('done'); }
    catch (x) { toast((x as Error).message); } finally { setBusy(false); }
  };

  return (
    <>
      <Header title="Enrol on IRD" back={() => nav(`/entry/${id}`)} />
      <form onSubmit={go} className="space-y-4 px-4 pb-6 lg:max-w-3xl">
        <Steps at={state === 'confirm' ? 1 : 2} />
        {drawPassed(e) && (
          <p className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">
            This bill's draw period ({e.periodStart} to {e.periodEnd}) is over and its draw was {e.drawDateApproximate ? 'around' : 'on'} {e.drawDate}.
            IRD's form may not accept bills from past periods. You can still try.
          </p>
        )}
        <p className="text-sm text-mut">Check what BillBox will fill in on IRD's form. Next, IRD's page opens inside the app with these details filled in.</p>
        {!NATIVE && !DESKTOP && !hasIrdHelper() && (
          <details className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">
            <summary className="cursor-pointer font-bold">To have IRD's form filled in this browser, add the BillBox helper (once)</summary>
            <ol className="mt-1 list-decimal space-y-0.5 pl-5">
              <li>Open <span className="mono">brave://extensions</span> (or <span className="mono">chrome://extensions</span>).</li>
              <li>Turn on <b>Developer mode</b>, click <b>Load unpacked</b>, choose the <span className="mono">BillBox6/extension</span> folder.</li>
              <li>Reload this page.</li>
            </ol>
            <p className="mt-1">Without it, IRD opens in a new tab and you copy the details yourself.</p>
          </details>
        )}
        <section className="card !py-1">
          <div className="flex items-center justify-between pt-2"><h2 className="text-sm font-bold">Bill details</h2>
            <button type="button" className="text-sm font-bold text-acc" onClick={() => nav(`/entry/${id}/edit`)}>Edit</button></div>
          <CopyRow label="Bill no." value={r.billNo} />
          <CopyRow label="Seller PAN" value={r.sellerPan} />
          <CopyRow label="Bill date" value={r.billDate + (r.billDateBs ? ` (${r.billDateBs})` : '')} />
          <CopyRow label="Billed total" value={rs(r.amount)} />
          <CopyRow label="Payment" value="Cash" />
        </section>
        <fieldset className="card space-y-3 lg:grid lg:grid-cols-2 lg:gap-x-4 lg:space-y-0 lg:gap-y-3">
          <legend className="px-1 text-sm font-bold">Your details</legend>
          <Field label="Name"><input className="field" value={name} onChange={ev => setName(ev.target.value)} autoComplete="name" required maxLength={80} /></Field>
          <Field label="Mobile number"><input className="field mono" inputMode="numeric" maxLength={10} value={mobile} onChange={ev => setMobile(ev.target.value.replace(/\D/g, ''))} required /></Field>
          <Field label="Address"><input className="field" value={address} onChange={ev => setAddress(ev.target.value)} placeholder="e.g. Baluwatar-4, Kathmandu" autoComplete="street-address" required maxLength={160} /></Field>
        </fieldset>
        <section className="rounded-2xl bg-card p-4 text-sm">
          <b className="block">On IRD's page</b>
          <ol className="mt-1 list-decimal space-y-0.5 pl-5 text-mut">
            <li>Check the green fields and the bill date.</li>
            <li>Complete the security check ("Verify you are human").</li>
            <li>Tap <b className="text-ink">Generate prize coupon</b>. BillBox saves the coupon and brings you back.</li>
          </ol>
        </section>
        <p className="text-xs text-mut">BillBox isn't part of IRD. It fills in the form on IRD's own website for you.</p>
        <button className="btn btn-acc" disabled={busy || !valid}>{state === 'open' ? 'IRD is open…' : 'Confirm and open IRD'}</button>
      </form>

      {(state === 'closed' || (!NATIVE && !DESKTOP && !hasIrdHelper())) && (
        <form onSubmit={manual} className="mx-4 mb-6 space-y-2 rounded-2xl border border-line bg-card p-4 lg:max-w-3xl">
          <p className="text-sm">{state === 'closed' ? 'No coupon was captured. If IRD showed one, type it here, or tap the button above to try again.' : 'Got the coupon on IRD\'s site? Type it here.'}</p>
          <div className="flex gap-2">
            <input className="field mono min-w-0" inputMode="numeric" placeholder="12-digit coupon" maxLength={12}
              value={coupon} onChange={ev => setCoupon(ev.target.value.replace(/\D/g, ''))} aria-label="Coupon number" />
            <button className="btn btn-alt !w-auto shrink-0 px-5" disabled={busy || coupon.length !== 12}>Save</button>
          </div>
        </form>
      )}
    </>
  );
}

/** 1 Check details · 2 IRD form · 3 Coupon saved */
function Steps({ at }: { at: 1 | 2 | 3 }) {
  const steps = ['Details', 'IRD form', 'Coupon'];
  return (
    <ol className="flex items-center gap-1" aria-label={`Step ${at} of 3`}>
      {steps.map((t, i) => {
        const n = i + 1, done = n < at, now = n === at;
        return (
          <li key={t} className="flex min-w-0 flex-1 items-center gap-1.5">
            <span className={`grid size-6 shrink-0 place-items-center rounded-full text-xs font-bold ${done ? 'bg-ok text-white' : now ? 'bg-acc text-white' : 'bg-line text-mut'}`}>{done ? '✓' : n}</span>
            <span className={`truncate text-xs font-bold ${now ? 'text-ink' : 'text-mut'}`}>{t}</span>
            {n < 3 && <span className="h-px min-w-2 flex-1 bg-line" aria-hidden />}
          </li>
        );
      })}
    </ol>
  );
}
