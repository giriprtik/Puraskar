export type EntryStatus = 'NotEligible' | 'NeedsRegistration' | 'Entered' | 'Won' | 'Claimed';
export type PayMethod = 'cash' | 'card' | 'wallet' | 'qr' | 'other' | 'esewa';

export interface User { id: string; phone: string; name: string | null; address?: string | null }
export interface Receipt { id: string; billNo: string; sellerPan: string; amount: number; billDate: string; billDateBs: string | null; payMethod: PayMethod; keptOriginal: boolean; sha256: string; details?: Record<string, unknown> | null }
export interface Entry {
  id: string; source: 'gateway' | 'upload'; payMethod: PayMethod; paymentId: string | null; receiptId: string | null;
  merchantName: string; amount: number; ticketNo: string | null; ticketSource: string | null;
  gatewayRef: string | null; gatewayName: string | null; status: EntryStatus;
  purchaseDate: string; periodStart: string; periodEnd: string; drawDate: string; drawDateApproximate: boolean;
  announcedOn: string | null; claimDeadline: string | null; claimDaysLeft: number | null; claimedAt: string | null;
  checklist: Record<string, boolean>;
}
export interface FeedItem {
  kind: 'payment' | 'receipt'; id: string; merchantName: string; sellerPan: string; amount: number; at: string;
  payMethod: PayMethod; gateway: string | null; refId: string | null; billState: 'pending' | 'saved' | 'no-bill';
  receipt: Receipt | null; entry: Entry | null;
}
export interface Config { esewaMode: string; cloudOcr: boolean; minimumAmount: number; claimWindowDays: number; merchants: { id: string; name: string; pan: string; area: string }[] }
export interface Gateway { name: string; status: string | null; refId: string | null; transactionCode: string | null; checkedAt: string | null; raw: string | null }
export interface Payment {
  id: string; merchantId: string; merchantName: string; amount: number; status: 'Initiated' | 'Completed' | 'Failed';
  transactionUuid: string; gateway: Gateway | null; receiptId: string | null; entryId: string | null; noBill?: boolean;
}
export interface DueReminder { paymentId: string; sequence: number; merchant: string; amount: number }
export interface GatewayInfo { id: 'esewa' | 'khalti'; name: string; enabled: boolean; mode: 'Sandbox' | 'Production' }
