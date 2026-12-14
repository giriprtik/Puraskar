import { useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { api, cached, post } from '../lib/api';
import { bsToAd, normBs } from '../lib/bsdate';
import { normalizeReceipt, shopName, toBillFields, type FullReceipt } from '../lib/receipt';
import type { FeedItem } from '../lib/types';
import { Header, useReceiptImage, useToast } from '../components/ui';
import ReceiptReview, { type ReviewSave } from '../components/ReceiptReview';

/** Correct anything read from a saved bill, on the same screen used when adding it. */
export default function EditBill() {
  const { id } = useParams(); const nav = useNavigate(); const qc = useQueryClient(); const toast = useToast();
  const feed = useQuery({ queryKey: ['feed'], queryFn: () => cached<FeedItem[]>('/api/feed') });
  const scanner = useQuery({ queryKey: ['scan-status'], queryFn: () => api<{ enabled: boolean }>('/api/scan/status'), staleTime: 300_000, retry: 0 });
  const item = feed.data?.find(i => i.entry?.id === id);
  const r = item?.receipt;
  const img = useReceiptImage(r?.id);
  const [busy, setBusy] = useState(false); const [err, setErr] = useState('');

  if (feed.isLoading) return <Header title="Edit bill" back={() => nav(-1)} />;
  if (!item?.entry || !r) return <><Header title="Edit bill" back={() => nav('/')} /><p className="px-4 text-mut">This bill was not found.</p></>;

  // Saved details (everything read from the bill), or the basic fields for bills saved before details were kept.
  const initial: FullReceipt = normalizeReceipt({
    ...((r.details ?? {}) as Partial<FullReceipt>),
    seller: { ...(((r.details as Partial<FullReceipt> | null)?.seller) ?? {}), name: ((r.details as Partial<FullReceipt> | null)?.seller?.name) ?? item.merchantName, pan: r.sellerPan, phones: ((r.details as Partial<FullReceipt> | null)?.seller?.phones) ?? [] },
    billNumber: r.billNo, dateAd: r.billDate, dateBs: r.billDateBs, total: r.amount, paymentMethod: r.payMethod,
  });

  const save = async (s: ReviewSave) => {
    const x = s.receipt, f = toBillFields(x);
    setBusy(true); setErr('');
    try {
      await post(`/api/receipts/${r.id}`, {
        billNo: f.billNo, sellerPan: f.pan, amount: f.amount, billDate: x.dateAd || (x.dateBs ? bsToAd(x.dateBs) : ''), billDateBs: x.dateBs ? normBs(x.dateBs) : '',
        merchantName: shopName(x) || item.merchantName, payMethod: x.paymentMethod ?? r.payMethod, details: { ...x, editedFields: s.edited },
      }, 'PUT');
      await qc.invalidateQueries({ queryKey: ['feed'] });
      toast('Bill updated'); nav(`/entry/${id}`, { replace: true });
    } catch (e) { setErr((e as Error).message); } finally { setBusy(false); }
  };

  return (
    <>
      <Header title="Edit bill" back={() => nav(`/entry/${id}`)} />
      {item.entry.ticketNo && <p className="mx-4 mb-3 rounded-xl bg-warnbg px-3 py-2 text-sm text-warn">Already enrolled on IRD (coupon {item.entry.ticketNo}). Changes here update BillBox only, not IRD's record.</p>}
      {img ? (
        <div className="lg:px-4">
          <ReceiptReview image={img} receipt={initial} source="Saved bill" revalidate={!!scanner.data?.enabled} status={null}
            paid={item.entry.paymentId ? { merchant: item.merchantName, amount: item.amount } : null} busy={busy} error={err} saveLabel="Save changes" onSave={save} />
        </div>
      ) : <p className="px-4 text-mut">Loading the bill photo…</p>}
    </>
  );
}
