import { useState } from 'react';
import { post } from '../lib/api';
import { store } from '../lib/store';
import type { User } from '../lib/types';

export default function Login() {
  const [phone, setPhone] = useState('');
  const [code, setCode] = useState('');
  const [step, setStep] = useState<'phone' | 'code'>('phone');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const [dev, setDev] = useState<string | null>(null);

  const send = async (e?: React.FormEvent) => {
    e?.preventDefault(); setBusy(true); setErr('');
    try {
      const r = await post<{ devCode: string | null }>('/api/auth/otp', { phone });
      setDev(r.devCode); setStep('code');
    } catch (x) { setErr((x as Error).message); } finally { setBusy(false); }
  };
  const verify = async (e: React.FormEvent) => {
    e.preventDefault(); setBusy(true); setErr('');
    try {
      const r = await post<{ token: string; user: User }>('/api/auth/verify', { phone, code, device: navigator.userAgent.slice(0, 80) });
      store.set('bb-token', r.token); store.set('bb-user', JSON.stringify(r.user));
      window.dispatchEvent(new Event('bb-auth'));
    } catch (x) { setErr((x as Error).message); } finally { setBusy(false); }
  };

  return (
    <div className="lg:grid lg:min-h-dvh lg:grid-cols-2">
    <section className="hidden flex-col justify-between bg-acc p-12 text-white lg:flex">
      <div className="flex items-center gap-3"><span className="grid size-11 place-items-center rounded-xl bg-white text-xl font-black text-acc">B</span><b className="text-xl">BillBox</b></div>
      <div className="max-w-md space-y-4">
        <h2 className="text-4xl font-extrabold leading-tight">Every bill counts for IRD's prize draw.</h2>
        <ul className="space-y-2 text-white/90">
          <li>✓ Scan paper bills or upload PDF e-bills</li>
          <li>✓ Seller PAN/VAT, totals and VAT checked for you</li>
          <li>✓ Cash bills enrolled on IRD, coupon saved</li>
          <li>✓ Pay shops with eSewa or Khalti</li>
        </ul>
      </div>
      <p className="text-sm text-white/70">BillBox isn't part of IRD. It keeps your bills and fills IRD's forms for you.</p>
    </section>
    <main className="mx-auto flex min-h-dvh w-full max-w-md flex-col justify-center gap-6 px-5 pb-[calc(40px+env(safe-area-inset-bottom))] pt-[env(safe-area-inset-top)]">
      <div>
        <div className="mb-5 grid size-14 place-items-center rounded-2xl bg-acc text-2xl font-black text-white lg:hidden" aria-hidden>B</div>
        <h1 className="text-3xl font-extrabold tracking-tight">BillBox</h1>
        <p className="mt-1 text-mut">Keep every bill, enrol it in IRD's prize draw, never miss a win.</p>
      </div>
      {step === 'phone' ? (
        <form onSubmit={send} className="space-y-3">
          <label className="block">
            <span className="field-label">Mobile number</span>
            <div className="flex items-center gap-2">
              <span className="mono shrink-0 rounded-xl border border-line bg-card px-3 py-3 text-mut">+977</span>
              <input className="field mono" inputMode="numeric" autoComplete="tel-national" placeholder="98XXXXXXXX" maxLength={10}
                value={phone} onChange={e => setPhone(e.target.value.replace(/\D/g, ''))} autoFocus />
            </div>
          </label>
          <button className="btn btn-acc" disabled={busy || phone.length !== 10}>{busy ? 'Sending…' : 'Send code'}</button>
        </form>
      ) : (
        <form onSubmit={verify} className="space-y-3">
          <label className="block">
            <span className="field-label">6-digit code sent to {phone}</span>
            <input className="field mono text-center text-2xl tracking-[0.4em]" inputMode="numeric" autoComplete="one-time-code" maxLength={6}
              value={code} onChange={e => setCode(e.target.value.replace(/\D/g, ''))} autoFocus />
          </label>
          {dev && <p className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">Development mode: your code is <b className="mono">{dev}</b></p>}
          <button className="btn btn-acc" disabled={busy || code.length !== 6}>{busy ? 'Checking…' : 'Sign in'}</button>
          <div className="flex justify-between text-sm font-semibold">
            <button type="button" className="text-mut" onClick={() => { setStep('phone'); setCode(''); }}>Change number</button>
            <button type="button" className="text-acc" onClick={() => send()} disabled={busy}>Resend code</button>
          </div>
        </form>
      )}
      {err && <p role="alert" className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">{err}</p>}
    </main>
    </div>
  );
}
