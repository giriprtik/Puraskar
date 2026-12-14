/**
 * Live framing checks for the bill scanner. Works on a small grayscale copy of each camera frame (≈ 160 px wide):
 * brightness, glare, sharpness, motion, where the paper is and whether it's straight. Pure, so it's unit-tested.
 */
export interface Box { x0: number; y0: number; x1: number; y1: number }
export interface FrameStats { brightness: number; glare: number; sharpness: number; motion: number; box: Box | null; tilt: number }

export function toGray(rgba: Uint8ClampedArray, w: number, h: number): Uint8Array {
  const g = new Uint8Array(w * h);
  for (let i = 0, j = 0; j < g.length; i += 4, j++) g[j] = (rgba[i] * 299 + rgba[i + 1] * 587 + rgba[i + 2] * 114) / 1000;
  return g;
}

/** Otsu threshold: splits paper (light) from background (dark). */
function otsu(g: Uint8Array): number {
  const hist = new Uint32Array(256); for (const v of g) hist[v]++;
  let sum = 0; for (let t = 0; t < 256; t++) sum += t * hist[t];
  let sumB = 0, wB = 0, best = 0, thr = 127;
  for (let t = 0; t < 256; t++) {
    wB += hist[t]; if (!wB) continue;
    const wF = g.length - wB; if (!wF) break;
    sumB += t * hist[t];
    const mB = sumB / wB, mF = (sum - sumB) / wF, between = wB * wF * (mB - mF) ** 2;
    if (between > best) { best = between; thr = t; }
  }
  return thr;
}

export function analyzeFrame(g: Uint8Array, w: number, h: number, prev?: Uint8Array): FrameStats {
  // Brightness of the lit part of the scene (97th percentile), so a small bill on a dark table isn't "too dark".
  const hist = new Uint32Array(256); let bright = 0;
  for (const v of g) { hist[v]++; if (v >= 250) bright++; }
  let acc = 0, brightness = 0;
  for (let v = 255; v >= 0; v--) { acc += hist[v]; if (acc >= g.length * 0.03) { brightness = v; break; } }
  const glare = bright / g.length;

  // Sharpness: variance of the Laplacian (higher = crisper text).
  let s = 0, s2 = 0, n = 0;
  for (let y = 1; y < h - 1; y++) for (let x = 1; x < w - 1; x++) {
    const i = y * w + x, lap = 4 * g[i] - g[i - 1] - g[i + 1] - g[i - w] - g[i + w];
    s += lap; s2 += lap * lap; n++;
  }
  const sharpness = n ? s2 / n - (s / n) ** 2 : 0;

  let motion = 0;
  if (prev && prev.length === g.length) { for (let i = 0; i < g.length; i++) motion += Math.abs(g[i] - prev[i]); motion /= g.length; }

  // Paper: rows/columns where most pixels are above the Otsu threshold.
  const thr = otsu(g);
  const rowFill = new Float32Array(h), colFill = new Float32Array(w);
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) if (g[y * w + x] > thr) { rowFill[y]++; colFill[x]++; }
  const rows: number[] = [], cols: number[] = [];
  for (let y = 0; y < h; y++) if (rowFill[y] / w > 0.12) rows.push(y);
  for (let x = 0; x < w; x++) if (colFill[x] / h > 0.12) cols.push(x);
  let box: Box | null = null, tilt = 0;
  if (rows.length > h * 0.1 && cols.length > w * 0.1) {
    box = { x0: cols[0] / w, y0: rows[0] / h, x1: (cols[cols.length - 1] + 1) / w, y1: (rows[rows.length - 1] + 1) / h };
    // Tilt: where the paper's left edge is near the top vs near the bottom of the box.
    const edgeAt = (y: number) => { for (let x = 0; x < w; x++) if (g[y * w + x] > thr) return x / w; return 0; };
    const yTop = Math.round(rows[0] + rows.length * 0.2), yBot = Math.round(rows[0] + rows.length * 0.8);
    tilt = edgeAt(yBot) - edgeAt(yTop);
  }
  return { brightness, glare, sharpness, motion, box, tilt };
}

export interface Advice { ok: boolean; msg: string }
/** One instruction at a time, most important first. `guide` is the on-screen frame in the same 0–1 coordinates. */
export function advise(s: FrameStats, guide: Box): Advice {
  if (s.brightness < 90) return { ok: false, msg: 'Too dark. Move to better light or turn on the torch.' };
  if (!s.box) return { ok: false, msg: 'Place the bill inside the frame, on a darker surface.' };
  if (s.glare > 0.12) return { ok: false, msg: 'Glare on the bill. Tilt the phone slightly.' };
  const gw = guide.x1 - guide.x0, gh = guide.y1 - guide.y0, bw = s.box.x1 - s.box.x0, bh = s.box.y1 - s.box.y0;
  const cx = (s.box.x0 + s.box.x1) / 2 - (guide.x0 + guide.x1) / 2, cy = (s.box.y0 + s.box.y1) / 2 - (guide.y0 + guide.y1) / 2;
  const edges = [s.box.x0 < 0.01, s.box.y0 < 0.01, s.box.x1 > 0.99, s.box.y1 > 0.99].filter(Boolean).length;
  if (edges >= 3) return { ok: false, msg: 'Too close. Move back so the whole bill fits.' };
  if (Math.max(bw / gw, bh / gh) < 0.6) return { ok: false, msg: 'Move closer. Fill the frame with the bill.' };
  if (Math.abs(cx) > gw * 0.15 || Math.abs(cy) > gh * 0.15) return { ok: false, msg: `Move the bill ${Math.abs(cx) > Math.abs(cy) ? (cx > 0 ? 'left' : 'right') : (cy > 0 ? 'up' : 'down')} into the frame.` };
  if (Math.abs(s.tilt) > 0.06) return { ok: false, msg: 'Straighten the bill so its edges line up with the frame.' };
  if (s.motion > 6) return { ok: false, msg: 'Hold steady…' };
  if (s.sharpness < 120) return { ok: false, msg: 'Blurry. Hold steady, or move back a little to focus.' };
  return { ok: true, msg: 'Hold still…' };
}

/**
 * Checks a finished photo (from the document camera, the system camera or the photo library) before reading it.
 * `cropped` = the image is already just the bill (document camera), so framing isn't checked.
 */
export function checkStill(s: FrameStats, cropped: boolean): string[] {
  const out: string[] = [];
  if (s.brightness < 90) out.push('The photo is too dark. Retake it in better light or with the torch.');
  if (s.glare > 0.12) out.push('There\'s glare on the bill. Tilt the phone a little so the light doesn\'t reflect.');
  if (s.sharpness < 90) out.push('The photo is blurry. Hold the phone steady and tap to focus before taking it.');
  if (!cropped) {
    if (!s.box) out.push('The bill is hard to find in the photo. Put it on a darker surface and fill the frame.');
    else if (Math.max(s.box.x1 - s.box.x0, s.box.y1 - s.box.y0) < 0.55) out.push('The bill is small in the photo. Move closer so it fills the frame.');
    else if (Math.abs(s.tilt) > 0.08) out.push('The bill is tilted. Line its edges up with the screen.');
  }
  return out;
}

/** Runs checkStill on a Blob (decoded and shrunk to 320 px wide). */
export async function checkPhoto(blob: Blob, cropped: boolean): Promise<string[]> {
  const bmp = await createImageBitmap(blob).catch(() => null);
  if (!bmp) return [];
  const w = 320, h = Math.max(1, Math.round(w * bmp.height / bmp.width));
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  const g = c.getContext('2d', { willReadFrequently: true })!;
  g.drawImage(bmp, 0, 0, w, h);
  return checkStill(analyzeFrame(toGray(g.getImageData(0, 0, w, h).data, w, h), w, h), cropped);
}
