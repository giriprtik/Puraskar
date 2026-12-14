import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { Browser } from '@capacitor/browser';
import { absolute, cached, post } from '../lib/api';
import { askNotify } from '../lib/notify';
import { NATIVE } from '../lib/platform';
import { store } from '../lib/store';
import type { Config, GatewayInfo } from '../lib/types';
import { Header, rs } from '../components/ui';

const GW_STYLE: Record<GatewayInfo['id'], { bg: string; ring: string; text: string }> = {
  esewa: { bg: 'bg-[#60bb46]', ring: 'outline-[#60bb46]', text: 'text-white' },
  khalti: { bg: 'bg-[#5c2d91]', ring: 'outline-[#5c2d91]', text: 'text-white' },
};
const TEST_LOGIN: Record<GatewayInfo['id'], string> = {
  esewa: 'eSewa ID 9806800001 (to …005) · password Nepal@123 · token 123456',
  khalti: 'Khalti ID 9800000000 (to …005) · MPIN 1111 · OTP 987654',
};
const initials = (n: string) => n.split(/\s+/).slice(0, 2).map(w => w[0]).join('').toUpperCase();

export default function Pay() {
  const nav = useNavigate();
  const cfg = useQuery({ queryKey: ['config'], queryFn: () => cached<Config>('/api/config'), staleTime: 300_000 });
  const gws = useQuery({ queryKey: ['gateways'], queryFn: () => cached<GatewayInfo[]>('/api/gateways'), staleTime: 300_000 });
  const [shop, setShop] = useState(''); const [q, setQ] = useState('');
  const [amount, setAmount] = useState('');
  const [gw, setGw] = useState<GatewayInfo['id'] | ''>('');
  const [busy, setBusy] = useState(false); const [err, setErr] = useState('');
  const v = parseFloat(amount), min = cfg.data?.minimumAmount ?? 100;
  const shops = useMemo(() => (cfg.data?.merchants ?? []).filter(m => !q || `${m.name} ${m.area}`.toLowerCase().includes(q.toLowerCase())), [cfg.data, q]);
  const enabled = (gws.data ?? []).filter(g => g.enabled);
  const chosen = gws.data?.find(g => g.id === (gw || enabled[0]?.id));
  const merchant = cfg.data?.merchants.find(m => m.id === shop);
  const ready = !!merchant && v >= 10 && !!chosen?.enabled;

  const pay = async () => {
    if (!ready || !chosen) return;
    setErr(''); setBusy(true);
    try {
      await askNotify();
      const r = await post<{ id: string; launchUrl: string }>('/api/payments',
        { merchantId: shop, amount: v, gateway: chosen.id, returnUrl: NATIVE ? 'billbox://payment' : location.href.split('#')[0] });
      const url = /^https?:/.test(r.launchUrl) ? r.launchUrl : absolute(r.launchUrl);
      if (NATIVE) {
        // The gateway opens in a secure sheet inside BillBox. It comes back via billbox://payment/<id>,
        // or we check with the gateway when the sheet is closed.
        store.set('bb-pending-pay', r.id);
        await Browser.open({ url, presentationStyle: 'fullscreen', toolbarColor: chosen.id === 'khalti' ? '#5c2d91' : '#60bb46' });
        nav(`/pay/${r.id}`);
      } else location.href = url;
    } catch (x) { setErr((x as Error).message); } finally { setBusy(false); }
  };

  return (
    <>
      <Header title="Pay a shop" />
      <div className="space-y-5 px-4 pb-40 lg:grid lg:grid-cols-[minmax(0,1fr)_380px] lg:items-start lg:gap-8 lg:space-y-0 lg:pb-6">
        <div className="min-w-0 space-y-5">
        <section>
          <h2 className="mb-2 flex items-center gap-2 text-sm font-bold"><span className="grid size-6 place-items-center rounded-full bg-ink text-xs text-paper">1</span>Shop</h2>
          {(cfg.data?.merchants.length ?? 0) > 4 && <input className="field mb-2" placeholder="Search shops" value={q} onChange={e => setQ(e.target.value)} />}
          <div className="space-y-2 lg:grid lg:grid-cols-2 lg:gap-2 lg:space-y-0" role="radiogroup" aria-label="Shop">
            {shops.map(m => (
              <button key={m.id} role="radio" aria-checked={shop === m.id} onClick={() => setShop(m.id)}
                className={`card flex w-full items-center gap-3 !py-3 text-left ${shop === m.id ? 'outline-2 outline-acc' : ''}`}>
                <span className="grid size-11 shrink-0 place-items-center rounded-xl bg-paper font-extrabold text-mut">{initials(m.name)}</span>
                <span className="min-w-0 flex-1"><b className="block truncate">{m.name}</b><span className="block truncate text-sm text-mut">{m.area} · PAN <span className="mono">{m.pan}</span></span></span>
                <span className={`grid size-6 shrink-0 place-items-center rounded-full border-2 ${shop === m.id ? 'border-acc bg-acc text-white' : 'border-line'}`} aria-hidden>{shop === m.id ? '✓' : ''}</span>
              </button>
            ))}
            {cfg.isLoading && <p className="text-mut">Loading shops…</p>}
            {cfg.data && !cfg.data.merchants.length && (
              <p className="card text-sm text-mut">No partner shops are set up on this server yet. Pay other shops in your eSewa or Khalti app as usual (IRD enters those payments automatically), then add the bill with the camera.</p>
            )}
          </div>
        </section>

        <section>
          <h2 className="mb-2 flex items-center gap-2 text-sm font-bold"><span className="grid size-6 place-items-center rounded-full bg-ink text-xs text-paper">2</span>Amount</h2>
          <div className="card !p-3">
            <label className="flex items-baseline gap-2">
              <span className="text-xl font-bold text-mut">Rs</span>
              <input className="mono min-w-0 flex-1 bg-transparent text-4xl font-extrabold outline-none" inputMode="decimal" placeholder="0" aria-label="Amount in rupees"
                value={amount} onChange={e => setAmount(e.target.value.replace(/[^\d.]/g, ''))} />
            </label>
            <div className="mt-3 flex flex-wrap gap-2">
              {[100, 500, 1000, 2000].map(n => <button key={n} onClick={() => setAmount(String(n))} className="rounded-full border border-line px-3 py-1.5 text-sm font-bold">{n.toLocaleString('en-IN')}</button>)}
            </div>
          </div>
          {v > 0 && <p className={`mt-2 rounded-xl px-3 py-2 text-sm ${v > min ? 'bg-okbg text-ok' : 'bg-warnbg text-warn'}`}>{v > min ? '✓ Enters the IRD prize draw automatically.' : `Over ${rs(min)} is needed to enter the draw.`}</p>}
        </section>

        </div>
        <aside className="min-w-0 space-y-5 lg:sticky lg:top-28">
        <section>
          <h2 className="mb-2 flex items-center gap-2 text-sm font-bold"><span className="grid size-6 place-items-center rounded-full bg-ink text-xs text-paper">3</span>Pay with</h2>
          <div className="grid grid-cols-1 gap-2 min-[360px]:grid-cols-2">
            {(gws.data ?? []).map(g => (
              <button key={g.id} disabled={!g.enabled} onClick={() => setGw(g.id)} aria-pressed={chosen?.id === g.id}
                className={`card flex min-h-20 flex-col items-start justify-between !p-3 text-left disabled:opacity-50 ${chosen?.id === g.id ? `outline-3 ${GW_STYLE[g.id].ring}` : ''}`}>
                <span className={`rounded-lg px-2 py-1 text-sm font-extrabold ${GW_STYLE[g.id].bg} ${GW_STYLE[g.id].text}`}>{g.name}</span>
                <span className="text-xs text-mut">{!g.enabled ? 'Not set up on this server' : g.mode === 'Sandbox' ? 'Sandbox: test money' : 'Wallet, bank, card'}</span>
              </button>
            ))}
          </div>
          {chosen?.mode === 'Sandbox' && chosen.enabled && (
            <details className="mt-2 rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">
              <summary className="cursor-pointer font-bold">Sandbox: no real money. Test login</summary>
              <p className="mt-1 mono break-words">{TEST_LOGIN[chosen.id]}</p>
            </details>
          )}
        </section>
        {err && <p role="alert" className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">{err}</p>}
        {/* Desktop: order summary with the pay button */}
        <section className="card hidden space-y-3 lg:block">
          <h2 className="font-bold">Summary</h2>
          <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
            <dt className="text-mut">Shop</dt><dd className="truncate text-right font-bold">{merchant?.name ?? '—'}</dd>
            <dt className="text-mut">Pay with</dt><dd className="text-right font-bold">{chosen?.name ?? '—'}</dd>
            <dt className="text-mut">Amount</dt><dd className="mono text-right text-lg font-extrabold">{v >= 10 ? rs(v) : '—'}</dd>
          </dl>
          <button className={`btn ${chosen ? `${GW_STYLE[chosen.id].bg} ${GW_STYLE[chosen.id].text}` : ''}`} disabled={busy || !ready} onClick={pay}>
            {busy ? `Opening ${chosen?.name ?? ''}…` : !merchant ? 'Choose a shop' : !(v >= 10) ? 'Enter the amount' : `Pay ${rs(v)}`}
          </button>
          <p className="text-xs text-mut">You confirm the payment on {chosen?.name ?? 'the provider'}'s secure page, then come back here.</p>
        </section>
        </aside>
      </div>

      {/* Phone: sticky pay bar above the tabs */}
      <div className="fixed inset-x-0 bottom-[calc(60px+env(safe-area-inset-bottom))] z-20 border-t border-line bg-card/95 px-4 py-3 backdrop-blur lg:hidden">
        <div className="mx-auto max-w-md">
          <button className={`btn ${chosen ? `${GW_STYLE[chosen.id].bg} ${GW_STYLE[chosen.id].text}` : ''}`} disabled={busy || !ready} onClick={pay}>
            {busy ? `Opening ${chosen?.name ?? ''}…` : !merchant ? 'Choose a shop' : !(v >= 10) ? 'Enter the amount' : `Pay ${rs(v)} with ${chosen?.name ?? '…'}`}
          </button>
          {merchant && v >= 10 && <p className="mt-1 truncate text-center text-xs text-mut">to {merchant.name} · you'll confirm on {chosen?.name}'s secure page</p>}
        </div>
      </div>
    </>
  );
}
