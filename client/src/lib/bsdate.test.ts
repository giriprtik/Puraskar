import { describe, expect, it } from 'vitest';
import bs from 'bikram-sambat';
import { adToBs, bsToAd, normBs, parseBs } from './bsdate';

describe('BS ↔ AD', () => {
  it('known new years', () => {
    expect(bsToAd('2081/01/01')).toBe('2024-04-13');
    expect(bsToAd('2082/01/01')).toBe('2025-04-14');
    expect(adToBs('2026-12-06')).toBe('2083/08/20');
  });
  it('accepts Devanagari and day-first', () => {
    expect(bsToAd('२०८३/०८/२०')).toBe('2026-12-06');
    expect(bsToAd('20-08-2083')).toBe('2026-12-06');
    expect(normBs('2083-8-20')).toBe('2083/08/20');
  });
  it('rejects impossible dates', () => {
    expect(bsToAd('2083/13/01')).toBeNull();
    expect(adToBs('2026-02-30')).toBeNull();
    expect(parseBs('83/08/20')).toBeNull();
  });
  it('agrees with an independent calendar library every day 2070–2088', () => {
    let checked = 0;
    for (let t = Date.UTC(2013, 3, 14); t < Date.UTC(2032, 3, 1); t += 86400000) {
      const d = new Date(t), ad = d.toISOString().slice(0, 10);
      const ours = adToBs(ad)!, theirs = bs.toBik_euro(ad).replace(/-/g, '/');
      expect(ours).toBe(theirs);
      expect(bsToAd(ours)).toBe(ad);
      checked++;
    }
    expect(checked).toBeGreaterThan(6900);
  });
});

import { normalizeReceipt } from './receipt';
describe('dates put in the wrong calendar', () => {
  it('moves an AD date out of the BS field', () => expect(normalizeReceipt({ dateBs: '2026-08-12' } as never)).toMatchObject({ dateAd: '2026-08-12', dateBs: '2083/04/27' }));
  it('moves a BS date out of the AD field', () => expect(normalizeReceipt({ dateAd: '2083/04/27' } as never)).toMatchObject({ dateAd: '2026-08-12', dateBs: '2083/04/27' }));
});
