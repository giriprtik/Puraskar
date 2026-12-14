import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';

interface Cycle { id: string; startBs: string; endBs: string; registrationClosesAt: string; drawDate: string; drawDateEstimated: boolean; dailyPrizeCount: number; bumperPrizeCount: number }

/** Start of a Nepal calendar day (draw time isn't published, so the draw counts down to the start of draw day). */
const nepalDay = (iso: string) => new Date(`${iso}T00:00:00+05:45`).getTime();

function left(ms: number) {
  const s = Math.max(0, Math.floor(ms / 1000));
  return { d: Math.floor(s / 86400), h: Math.floor(s / 3600) % 24, m: Math.floor(s / 60) % 60, s: s % 60 };
}

function Timer({ label, to, note }: { label: string; to: number; note: string }) {
  const [now, setNow] = useState(Date.now());
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 1000); return () => clearInterval(t); }, []);
  const t = left(to - now);
  return (
    <div className="min-w-0">
      <p className="text-sm font-bold text-mut">{label}</p>
      <p className="mono mt-1 text-2xl font-extrabold tabular-nums" aria-live="off">
        {t.d > 0 && <>{t.d}<span className="text-sm text-mut">d </span></>}
        {String(t.h).padStart(2, '0')}<span className="text-sm text-mut">h </span>
        {String(t.m).padStart(2, '0')}<span className="text-sm text-mut">m </span>
        {String(t.s).padStart(2, '0')}<span className="text-sm text-mut">s</span>
      </p>
      <p className="text-xs text-mut">{note}</p>
    </div>
  );
}

const fmt = (ms: number) => new Date(ms).toLocaleString('en-GB', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'Asia/Kathmandu' });

/** Home card: time left to register this fortnight's cash bills, and to the next draw (from /api/lottery/cycles). */
export default function DrawCountdown() {
  const q = useQuery({ queryKey: ['cycles'], queryFn: () => api<Cycle[]>('/api/lottery/cycles?count=2'), refetchInterval: 15 * 60_000 });
  const [now, setNow] = useState(Date.now());
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 60_000); return () => clearInterval(t); }, []);
  const c = q.data?.find(x => new Date(x.registrationClosesAt).getTime() > now);
  if (!c) return null;
  const closes = new Date(c.registrationClosesAt).getTime(), draw = nepalDay(c.drawDate);
  return (
    <section className="card">
      <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-1">
        <h2 className="font-bold">This draw period</h2>
        <span className="mono text-sm text-mut">{c.startBs}–{c.endBs.slice(8)} BS · {c.dailyPrizeCount} daily + {c.bumperPrizeCount} bumper prizes</span>
      </div>
      {draw - closes < 60_000 ? (
        // Usual case: registration closes at 11:59 pm and the draw is the next day, so one clock covers both.
        <div className="mt-3">
          <Timer label={c.drawDateEstimated ? 'Next draw (estimated)' : 'Next draw'} to={draw}
            note={`${fmt(draw)}${c.drawDateEstimated ? ' · IRD can move it' : ''}. Register cash bills from this period by ${fmt(closes)}, 11:59 pm.`} />
        </div>
      ) : (
        // IRD announced a later draw day: the registration deadline and the draw are different moments.
        <div className="mt-3 grid grid-cols-1 gap-4 sm:grid-cols-2">
          <Timer label="Register cash bills by" to={closes} note={`${fmt(closes)}, 11:59 pm`} />
          <Timer label={c.drawDateEstimated ? 'Draw (estimated)' : 'Draw'} to={draw} note={`${fmt(draw)}${c.drawDateEstimated ? ' · IRD can move it' : ''}`} />
        </div>
      )}
    </section>
  );
}
