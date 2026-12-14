import { useQuery } from '@tanstack/react-query';
import { api } from '../lib/api';

interface RuleResult { code: string; field: string; severity: 'Info' | 'Warn' | 'Block'; message: string }
interface Cycle { id: string; startBs: string; endBs: string; registrationClosesAt: string; drawDate: string; drawDateEstimated: boolean; claimDeadline: string; dailyPrizeCount: number; bumperPrizeCount: number; status: string }
interface Rules { channel: 'Digital' | 'Cash'; status: string; passed: boolean; cycle: Cycle | null; results: RuleResult[]; formResults?: RuleResult[] }

const day = (iso: string) => new Date(iso.length > 10 ? iso : iso + 'T00:00:00').toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Asia/Kathmandu' });
const TONE = { Block: 'border-acc/30 bg-acc/5 text-acc', Warn: 'border-warn/30 bg-warnbg text-warn', Info: 'border-line bg-line-soft text-mut' } as const;
const STATUS: Record<string, string> = {
  AutoEnrolled: 'Entered automatically', PendingRegistration: 'Ready to register on IRD', Registered: 'Registered on IRD',
  Ineligible: 'Not eligible', Expired: 'Registration window closed', Draft: 'Not checked',
};

/** The server's IRD rules for one saved bill (BillBox.Lottery): blocks, warnings and the draw cycle. */
export default function RulesCheck({ entryId, version }: { entryId: string; version: string }) {
  const q = useQuery({ queryKey: ['rules', entryId, version], queryFn: () => api<Rules>(`/api/entries/${entryId}/rules`) });
  if (q.isLoading) return <section className="card text-sm text-mut">Checking IRD rules…</section>;
  if (!q.data) return null;
  const { cycle, results } = q.data;
  const shown = results.filter(r => r.severity !== 'Info'), info = [...results, ...(q.data.formResults ?? [])].filter(r => r.severity === 'Info');
  const form = (q.data.formResults ?? []).filter(r => r.severity !== 'Info');
  return (
    <section className="card space-y-3">
      <div className="flex items-center justify-between gap-2">
        <h2 className="font-bold">IRD rules check</h2>
        <span className={`pill ${q.data.passed ? 'bg-okbg text-ok' : 'bg-acc/10 text-acc'}`}>{q.data.passed ? '✓ ' : ''}{STATUS[q.data.status] ?? q.data.status}</span>
      </div>
      {cycle && q.data.passed && (
        <dl className="grid grid-cols-2 gap-x-4 gap-y-1 text-sm">
          <dt className="text-mut">Draw period</dt><dd className="mono text-right">{cycle.startBs}–{cycle.endBs.slice(8)} BS</dd>
          {q.data.status === 'PendingRegistration' && <><dt className="text-mut">Register by</dt><dd className="text-right">{day(cycle.registrationClosesAt)}, 11:59 pm</dd></>}
          <dt className="text-mut">Draw</dt><dd className="text-right">{cycle.drawDateEstimated ? 'around ' : ''}{day(cycle.drawDate)}</dd>
          <dt className="text-mut">Prizes</dt><dd className="text-right">{cycle.dailyPrizeCount} daily + {cycle.bumperPrizeCount} bumper</dd>
          <dt className="text-mut">Claim by</dt><dd className="text-right">{day(cycle.claimDeadline)}</dd>
        </dl>
      )}
      {shown.length > 0 && (
        <ul className="space-y-1.5">
          {shown.map((r, i) => <li key={i} className={`rounded-lg border px-3 py-2 text-sm ${TONE[r.severity]}`}><b>{r.severity === 'Block' ? 'Problem' : 'Check'}:</b> {r.message}</li>)}
        </ul>
      )}
      {q.data.passed && form.length > 0 && (
        <div className="rounded-lg border border-warn/30 bg-warnbg px-3 py-2 text-sm text-warn">
          <b>Before you register on IRD:</b>
          <ul className="mt-1 list-disc pl-5">{form.map((r, i) => <li key={i}>{r.message}</li>)}</ul>
          <p className="mt-1 text-xs">Add them in your profile, or type them on the IRD step.</p>
        </div>
      )}
      {info.length > 0 && (
        <details className="text-sm text-mut"><summary className="cursor-pointer font-bold">Notes ({info.length})</summary>
          <ul className="mt-1 list-disc space-y-1 pl-5">{info.map((r, i) => <li key={i}>{r.message}</li>)}</ul></details>
      )}
    </section>
  );
}
