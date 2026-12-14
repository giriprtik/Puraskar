import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from 'react-router-dom';
import { cached } from '../lib/api';
import { fiscalYear } from '../lib/parse';
import type { FeedItem } from '../lib/types';
import { Header, METHOD_LABEL, StatusPill, rs } from '../components/ui';
import DrawCountdown from '../components/DrawCountdown';

const linkFor = (i: FeedItem) => i.kind === 'payment' && i.billState === 'pending' ? `/scan/${i.id}` : i.entry ? `/entry/${i.entry.id}` : i.kind === 'payment' ? `/pay/${i.id}` : '/';

export default function Home() {
  const nav = useNavigate();
  const { data, isLoading, error } = useQuery({ queryKey: ['feed'], queryFn: () => cached<FeedItem[]>('/api/feed') });
  const items = data ?? [];
  const todo = items.filter(i => i.entry?.status === 'NeedsRegistration');
  const byFy = new Map<string, FeedItem[]>();
  for (const i of items) { const fy = fiscalYear(i.receipt?.billDate ?? i.at.slice(0, 10)); byFy.set(fy, [...(byFy.get(fy) ?? []), i]); }
  const thisFy = fiscalYear(new Date());
  const fyItems = byFy.get(thisFy) ?? [];
  const stats: [string, string, string?][] = [
    ['Bills this year', String(fyItems.length), `FY ${thisFy}`],
    ['Prize coupons', String(items.filter(i => i.entry?.ticketNo).length)],
    ['In the draw', String(items.filter(i => i.entry && ['Entered', 'Won', 'Claimed'].includes(i.entry.status)).length)],
    ['Spent this year', rs(fyItems.reduce((a, i) => a + i.amount, 0))],
  ];

  return (
    <>
      <Header title="My bills" right={<Link to="/add" className="btn btn-acc hidden !w-auto px-5 lg:flex">＋ Add a bill</Link>} />
      <div className="space-y-5 px-4 pb-4">
        <Link to="/add" className="btn btn-acc lg:hidden">＋ Add a bill</Link>

        <DrawCountdown />

        {/* Desktop: totals at a glance */}
        <div className="hidden grid-cols-4 gap-4 lg:grid">
          {stats.map(([label, value, sub]) => (
            <div key={label} className="card">
              <p className="text-sm font-bold text-mut">{label}</p>
              <p className="mono mt-1 text-2xl font-extrabold">{value}</p>
              {sub && <p className="text-xs text-mut">{sub}</p>}
            </div>
          ))}
        </div>

        {todo.length > 0 && (
          <section className="card border-warn/40 bg-warnbg">
            <h2 className="font-bold text-warn">{todo.length} cash bill{todo.length > 1 ? 's' : ''} to enrol</h2>
            <p className="mt-1 text-sm text-warn">IRD only enters cash bills if you register them on prize.ird.gov.np. BillBox fills the form for you.</p>
          </section>
        )}

        {isLoading && <p className="text-mut">Loading…</p>}
        {error && !data && <p className="rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">{(error as Error).message}</p>}
        {!isLoading && items.length === 0 && (
          <div className="card text-center">
            <p className="font-bold">No bills yet</p>
            <p className="mt-1 text-sm text-mut">Take a photo of any bill over Rs 100 from a PAN-registered shop. BillBox reads it and keeps it safe.</p>
          </div>
        )}

        {[...byFy.entries()].map(([fy, list]) => (
          <section key={fy}>
            <h2 className="mb-2 flex items-baseline justify-between text-sm font-bold text-mut">
              <span>Fiscal year {fy}</span>
              <span className="mono">{list.filter(i => i.entry?.ticketNo).length} coupon{list.filter(i => i.entry?.ticketNo).length === 1 ? '' : 's'}</span>
            </h2>
            <ul className="space-y-2 lg:hidden">
              {list.map(i => (
                <li key={i.kind + i.id}>
                  <Link to={linkFor(i)} className="card flex items-center gap-3 !py-3">
                    <div className="min-w-0 flex-1">
                      <p className="truncate font-bold">{i.merchantName}</p>
                      <p className="truncate text-sm text-mut">
                        {i.receipt?.billDateBs ?? i.receipt?.billDate ?? i.at.slice(0, 10)} · {METHOD_LABEL[i.payMethod] ?? i.payMethod}
                        {i.entry?.ticketNo && <> · <span className="mono">#{i.entry.ticketNo}</span></>}
                      </p>
                    </div>
                    <div className="shrink-0 text-right">
                      <p className="mono font-bold">{rs(i.amount)}</p>
                      {i.entry ? <StatusPill s={i.entry.status} /> : i.billState === 'pending' && <span className="pill bg-warnbg text-warn">Add bill photo</span>}
                    </div>
                  </Link>
                </li>
              ))}
            </ul>
            <div className="hidden overflow-hidden rounded-[18px] border border-line bg-card lg:block">
              <table className="w-full text-left text-sm">
                <thead className="bg-paper/60 text-xs uppercase tracking-wide text-mut">
                  <tr><th className="px-4 py-3">Shop</th><th className="px-4 py-3">Bill date</th><th className="px-4 py-3">Bill no.</th><th className="px-4 py-3">Paid by</th><th className="px-4 py-3">Coupon</th><th className="px-4 py-3 text-right">Amount</th><th className="px-4 py-3">Status</th></tr>
                </thead>
                <tbody>
                  {list.map(i => (
                    <tr key={i.kind + i.id} onClick={() => nav(linkFor(i))} className="cursor-pointer border-t border-line hover:bg-paper/60">
                      <td className="max-w-64 truncate px-4 py-3 font-bold"><Link to={linkFor(i)} onClick={e => e.stopPropagation()}>{i.merchantName}</Link></td>
                      <td className="px-4 py-3 whitespace-nowrap">{i.receipt?.billDate ?? i.at.slice(0, 10)}{i.receipt?.billDateBs && <span className="block text-xs text-mut">{i.receipt.billDateBs} BS</span>}</td>
                      <td className="mono px-4 py-3">{i.receipt?.billNo ?? '—'}</td>
                      <td className="px-4 py-3">{METHOD_LABEL[i.payMethod] ?? i.payMethod}</td>
                      <td className="mono px-4 py-3 whitespace-nowrap">{i.entry?.ticketNo ?? <span className="text-mut">—</span>}</td>
                      <td className="mono px-4 py-3 text-right font-bold whitespace-nowrap">{rs(i.amount)}</td>
                      <td className="px-4 py-3">{i.entry ? <StatusPill s={i.entry.status} /> : i.billState === 'pending' && <span className="pill bg-warnbg text-warn">Add bill photo</span>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        ))}
      </div>
    </>
  );
}
