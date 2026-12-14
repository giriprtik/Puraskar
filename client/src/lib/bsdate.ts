/**
 * Exact Bikram Sambat ↔ Gregorian conversion (month lengths from the official calendar, via nepali-date-converter).
 * BS dates are written YYYY/MM/DD, AD dates YYYY-MM-DD. Devanagari digits are accepted.
 */
import NepaliDate from 'nepali-date-converter';

const DEV = '०१२३४५६७८९';
const ascii = (s: string) => s.replace(/[०-९]/g, c => String(DEV.indexOf(c)));
const pad = (n: number) => String(n).padStart(2, '0');
// BS 2050 = 1993 AD. Years below that are left out on purpose: "2026-08-12" is an AD date, not BS 2026.
export const MIN_BS_YEAR = 2050, MAX_BS_YEAR = 2089;

/** "2083/08/20", "२०८३-८-२०", "20/08/2083" → [2083, 8, 20], or null. */
export function parseBs(s: string): [number, number, number] | null {
  const p = ascii(s ?? '').trim().split(/[\/\-.\s]+/).filter(Boolean).map(Number);
  if (p.length !== 3 || p.some(isNaN)) return null;
  const [y, m, d] = String(p[0]).length === 4 ? p : String(p[2]).length === 4 ? [p[2], p[1], p[0]] : [NaN, NaN, NaN];
  if (!(y >= MIN_BS_YEAR && y <= MAX_BS_YEAR && m >= 1 && m <= 12 && d >= 1 && d <= 32)) return null;
  return [y, m, d];
}

/** BS "2083/08/20" → AD "2026-12-06", or null if it isn't a real BS date. */
export function bsToAd(bs: string): string | null {
  const p = parseBs(bs);
  if (!p) return null;
  try {
    const nd = new NepaliDate(p[0], p[1] - 1, p[2]);
    // Reject days that don't exist in that BS month (the library rolls them over).
    if (nd.getYear() !== p[0] || nd.getMonth() !== p[1] - 1 || nd.getDate() !== p[2]) return null;
    const js = nd.toJsDate();
    return `${js.getFullYear()}-${pad(js.getMonth() + 1)}-${pad(js.getDate())}`;
  } catch { return null; }
}

/** AD "2026-12-06" → BS "2083/08/20", or null. */
export function adToBs(ad: string): string | null {
  const m = ascii(ad ?? '').match(/^(\d{4})-(\d{1,2})-(\d{1,2})$/);
  if (!m) return null;
  const js = new Date(+m[1], +m[2] - 1, +m[3]);
  if (js.getMonth() !== +m[2] - 1) return null;
  try { const nd = new NepaliDate(js); return `${nd.getYear()}/${pad(nd.getMonth() + 1)}/${pad(nd.getDate())}`; }
  catch { return null; }
}

/** Normalises a typed BS date to YYYY/MM/DD (or returns it unchanged if it can't be read). */
export const normBs = (s: string) => { const p = parseBs(s); return p ? `${p[0]}/${pad(p[1])}/${pad(p[2])}` : s; };
