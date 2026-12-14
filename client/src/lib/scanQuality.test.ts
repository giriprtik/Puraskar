import { describe, expect, it } from 'vitest';
import { advise, analyzeFrame } from './scanQuality';

const W = 160, H = 240, GUIDE = { x0: 0.08, y0: 0.08, x1: 0.92, y1: 0.92 };
/** Dark table with a white "bill" carrying black text stripes. */
function frame(x0: number, y0: number, x1: number, y1: number, opts: { shift?: number; bg?: number; phase?: number } = {}) {
  const g = new Uint8Array(W * H).fill(opts.bg ?? 40);
  for (let y = Math.round(y0 * H); y < Math.round(y1 * H); y++) {
    const off = Math.round((opts.shift ?? 0) * W * ((y / H) - 0.5));
    for (let x = Math.round(x0 * W) + off; x < Math.round(x1 * W) + off; x++) {
      if (x < 0 || x >= W) continue;
      g[y * W + x] = ((y + (opts.phase ?? 0)) % 6 < 2 && x % 9 < 6) ? 20 : 235;
    }
  }
  return g;
}

describe('scanner advice', () => {
  it('accepts a well-framed bill', () => expect(advise(analyzeFrame(frame(0.1, 0.1, 0.9, 0.9), W, H), GUIDE).ok).toBe(true));
  it('asks to move closer', () => expect(advise(analyzeFrame(frame(0.35, 0.35, 0.65, 0.65), W, H), GUIDE).msg).toMatch(/closer/));
  it('asks to centre', () => expect(advise(analyzeFrame(frame(0.4, 0.1, 1.0, 0.9), W, H), GUIDE).msg).toMatch(/left/));
  it('asks to straighten', () => expect(advise(analyzeFrame(frame(0.15, 0.1, 0.85, 0.9, { shift: 0.3 }), W, H), GUIDE).msg).toMatch(/Straighten/));
  it('says too dark', () => expect(advise(analyzeFrame(new Uint8Array(W * H).fill(20), W, H), GUIDE).msg).toMatch(/dark/));
  it('says hold steady when frames move', () => {
    const a = frame(0.1, 0.1, 0.9, 0.9), b = frame(0.12, 0.1, 0.92, 0.9, { phase: 3 });
    expect(advise(analyzeFrame(b, W, H, a), GUIDE).msg).toMatch(/steady/);
  });
});

import { checkStill } from './scanQuality';
describe('photo check', () => {
  it('passes a good photo', () => expect(checkStill(analyzeFrame(frame(0.1, 0.1, 0.9, 0.9), W, H), false)).toEqual([]));
  it('flags a small bill', () => expect(checkStill(analyzeFrame(frame(0.38, 0.38, 0.62, 0.62), W, H), false).join()).toMatch(/small|hard to find/));
  it('flags a dark photo', () => expect(checkStill(analyzeFrame(new Uint8Array(W * H).fill(25), W, H), true).join()).toMatch(/dark/));
  it('flags blur', () => expect(checkStill(analyzeFrame(new Uint8Array(W * H).fill(200), W, H), true).join()).toMatch(/blurry/));
  it('skips framing for document-camera scans', () => expect(checkStill(analyzeFrame(frame(0, 0, 1, 1), W, H), true)).toEqual([]));
});
