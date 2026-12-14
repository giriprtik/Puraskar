import { useEffect, useState } from 'react';
import { HashRouter, NavLink, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider, useQueryClient } from '@tanstack/react-query';
import { App as CapApp } from '@capacitor/app';
import { Browser } from '@capacitor/browser';
import { LocalNotifications } from '@capacitor/local-notifications';
import { onOfflineChange, token } from './lib/api';
import { dueReminders, reminderText } from './lib/notify';
import { warmOcr } from './lib/ocr';
import { NATIVE } from './lib/platform';
import { store } from './lib/store';
import type { DueReminder } from './lib/types';
import { ToastProvider, useOnline } from './components/ui';
import Login from './screens/Login';
import Home from './screens/Home';
import AddBill from './screens/AddBill';
import Entry from './screens/Entry';
import Me from './screens/Me';
import Pay from './screens/Pay';
import Payment from './screens/Payment';
import IrdConfirm from './screens/IrdConfirm';
import EditBill from './screens/EditBill';

const qc = new QueryClient({ defaultOptions: { queries: { retry: 1, staleTime: 15_000, refetchOnWindowFocus: true } } });

const NAV: [string, string, string][] = [['/', '🧾', 'Bills'], ['/pay', '💳', 'Pay'], ['/add', '📷', 'Add bill'], ['/me', '👤', 'Profile']];

/** Wide screens (Mac/desktop browser): a left sidebar instead of the phone's bottom tabs. */
function Sidebar() {
  const item = ({ isActive }: { isActive: boolean }) =>
    `flex items-center gap-3 rounded-xl px-3 py-2.5 font-bold ${isActive ? 'bg-acc text-white' : 'text-ink hover:bg-paper'}`;
  return (
    <aside className="fixed inset-y-0 left-0 z-30 hidden w-60 flex-col border-r border-line bg-card px-4 py-6 lg:flex">
      <div className="mb-8 flex items-center gap-3 px-2">
        <span className="grid size-10 place-items-center rounded-xl bg-acc text-lg font-black text-white" aria-hidden>B</span>
        <span><b className="block text-lg leading-tight">BillBox</b><span className="text-xs text-mut">IRD prize bills</span></span>
      </div>
      <nav className="space-y-1" aria-label="Main">
        {NAV.map(([to, icon, label]) => <NavLink key={to} to={to} end={to === '/'} className={item}><span aria-hidden>{icon}</span>{label}</NavLink>)}
      </nav>
      <p className="mt-auto px-2 text-xs text-mut">BillBox isn't part of IRD. It keeps your bills and fills IRD's forms for you.</p>
    </aside>
  );
}

function Tabs() {
  const tab = ({ isActive }: { isActive: boolean }) => `flex flex-1 flex-col items-center gap-0.5 py-2 text-xs font-bold ${isActive ? 'text-acc' : 'text-mut'}`;
  return (
    <nav className="fixed inset-x-0 bottom-0 z-20 flex lg:hidden border-t border-line bg-card/95 pb-[env(safe-area-inset-bottom)] pl-[env(safe-area-inset-left)] pr-[env(safe-area-inset-right)] backdrop-blur">
      {NAV.map(([to, icon, label]) => <NavLink key={to} to={to} end={to === '/'} className={tab}><span className="text-lg" aria-hidden>{icon}</span>{label}</NavLink>)}
    </nav>
  );
}

/** Gateway returns, deep links and notification taps → routes. */
function DeepLinks() {
  const nav = useNavigate(), client = useQueryClient();
  useEffect(() => {
    // Browser: eSewa → server → back to us with ?paid=<id> / ?failed=<reason>&id=<id> / ?scan=<id>
    const q = new URLSearchParams(location.search);
    const id = q.get('paid') ?? q.get('id');
    if (location.search) history.replaceState(null, '', location.pathname + location.hash);
    if (q.get('scan')) nav(`/scan/${q.get('scan')}`); else if (id) nav(`/pay/${id}`);

    if (!NATIVE) return;
    const subs = [
      // eSewa → our server → /pay/done page → billbox://payment/<id>
      CapApp.addListener('appUrlOpen', ev => {
        const m = ev.url.match(/^billbox:\/\/payment\/([^?#/]+)/i);
        if (!m) return;
        Browser.close().catch(() => {});
        client.invalidateQueries({ queryKey: ['payment', decodeURIComponent(m[1])] });
        nav(`/pay/${decodeURIComponent(m[1])}`);
      }),
      // The user closed the eSewa sheet without coming back through the link: re-check.
      Browser.addListener('browserFinished', () => {
        const pid = store.get('bb-pending-pay');
        if (pid) { client.invalidateQueries({ queryKey: ['payment', pid] }); nav(`/pay/${pid}`); }
      }),
      LocalNotifications.addListener('localNotificationActionPerformed', a => {
        const pid = a.notification.extra?.paymentId;
        if (pid) nav(`/scan/${pid}`);
      }),
    ];
    return () => { subs.forEach(s => s.then(h => h.remove()).catch(() => {})); };
  }, [nav, client]);
  return null;
}

/** Browser only: shows due bill reminders as a system notification or an in-app banner. */
function WebReminders() {
  const nav = useNavigate();
  const [r, setR] = useState<DueReminder | null>(null);
  useEffect(() => {
    if (NATIVE) return;
    const tick = async () => {
      for (const d of await dueReminders()) {
        const t = reminderText(d);
        if ('Notification' in window && Notification.permission === 'granted') {
          const n = new Notification(t.title, { body: t.body, tag: 'bill-' + d.paymentId, icon: 'icon.svg' });
          n.onclick = () => { focus(); nav(`/scan/${d.paymentId}`); n.close(); };
        } else setR(d);
      }
    };
    tick(); const iv = setInterval(tick, 15000);
    return () => clearInterval(iv);
  }, [nav]);
  if (!r) return null;
  const t = reminderText(r);
  return (
    <button className="fixed inset-x-3 top-[calc(8px+env(safe-area-inset-top))] z-40 mx-auto max-w-md rounded-2xl bg-ink p-3 text-left text-paper shadow-xl"
      onClick={() => { setR(null); nav(`/scan/${r.paymentId}`); }}>
      <small className="opacity-70">BillBox · now</small><b className="block">{t.title}</b><small>{t.body}</small>
    </button>
  );
}

/** Tapping "Add bill" again starts a new bill instead of leaving the old one on screen. */
function FreshAddBill() { return <AddBill key={useLocation().key} />; }

function Shell() {
  const [online, setOnline] = useOnline();
  useEffect(() => { onOfflineChange(v => setOnline(!v)); warmOcr(); }, [setOnline]);
  return (
    <div className="min-h-dvh w-full overflow-x-hidden pb-[calc(80px+env(safe-area-inset-bottom))] lg:pb-10 lg:pl-60">
      <Sidebar />
      <div className="mx-auto w-full max-w-md lg:max-w-6xl lg:px-6">
      <DeepLinks /><WebReminders />
      {!online && <p className="bg-warnbg px-4 py-2 pt-[calc(8px+env(safe-area-inset-top))] text-center text-sm font-semibold text-warn">Offline: showing your saved bills.</p>}
      <Routes>
        <Route path="/" element={<Home />} />
        <Route path="/pay" element={<Pay />} />
        <Route path="/pay/:id" element={<Payment />} />
        <Route path="/add" element={<FreshAddBill />} />
        <Route path="/scan/:pid" element={<AddBill />} />
        <Route path="/entry/:id" element={<Entry />} />
        <Route path="/entry/:id/ird" element={<IrdConfirm />} />
        <Route path="/entry/:id/edit" element={<EditBill />} />
        <Route path="/me" element={<Me />} />
        <Route path="*" element={<Home />} />
      </Routes>
      </div>
      <Tabs />
    </div>
  );
}

export default function App() {
  const [signedIn, setSignedIn] = useState(!!token());
  useEffect(() => { const f = () => setSignedIn(!!token()); addEventListener('bb-auth', f); return () => removeEventListener('bb-auth', f); }, []);
  return (
    <QueryClientProvider client={qc}>
      <ToastProvider>
        <HashRouter>{signedIn ? <Shell /> : <Login />}</HashRouter>
      </ToastProvider>
    </QueryClientProvider>
  );
}
