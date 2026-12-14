/**
 * PDF bills (e-bills, invoices emailed by shops, scans saved as PDF), including PDFs that hold several bills.
 * - Digital PDFs carry their text: we read it exactly (no OCR guessing), split it into one bill per invoice
 *   (lib/billSplit.ts) and crop each bill's part of the page as its image.
 * - Scanned pages (no text) come back as one picture per page, to be read like a photo
 *   (the cloud reader can still find several bills on one picture).
 * pdf.js is loaded only when a PDF is picked.
 */
import { splitBills, type Line } from './billSplit';

const MAX_PAGES = 20, WIDTH = 1600, MARGIN = 24;

export interface PdfBill { image: Blob; text: string; page: number }
export interface PdfResult { bills: PdfBill[]; pages: number; scanned: boolean }

const toBlob = (c: HTMLCanvasElement) =>
  new Promise<Blob>((ok, no) => c.toBlob(b => (b ? ok(b) : no(new Error('Could not draw the PDF.'))), 'image/jpeg', 0.9));

/** Copies [y0, y1) of each page canvas listed and stacks the pieces into one image. */
async function crop(parts: { canvas: HTMLCanvasElement; x0: number; x1: number; y0: number; y1: number }[]): Promise<Blob> {
  const out = document.createElement('canvas');
  out.width = Math.max(1, ...parts.map(p => p.x1 - p.x0)); out.height = Math.max(1, parts.reduce((h, p) => h + (p.y1 - p.y0), 0));
  const g = out.getContext('2d')!; g.fillStyle = '#fff'; g.fillRect(0, 0, out.width, out.height);
  let y = 0;
  for (const p of parts) { const w = p.x1 - p.x0, h = p.y1 - p.y0; g.drawImage(p.canvas, p.x0, p.y0, w, h, 0, y, w, h); y += h; }
  return toBlob(out);
}

export async function readPdf(file: Blob): Promise<PdfResult> {
  const pdfjs = await import('pdfjs-dist');
  pdfjs.GlobalWorkerOptions.workerSrc = (await import('pdfjs-dist/build/pdf.worker.min.mjs?url')).default;
  const task = pdfjs.getDocument({ data: new Uint8Array(await file.arrayBuffer()) });
  const doc = await task.promise;
  try {
    const n = Math.min(doc.numPages, MAX_PAGES);
    const canvases: HTMLCanvasElement[] = [];
    const lines: Line[] = [];
    const textless: number[] = [];
    for (let p = 1; p <= n; p++) {
      const page = await doc.getPage(p);
      const base = page.getViewport({ scale: 1 }), scale = WIDTH / base.width;
      const vp = page.getViewport({ scale });
      const c = document.createElement('canvas');
      c.width = Math.round(vp.width); c.height = Math.round(vp.height);
      const g = c.getContext('2d')!; g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height);
      await page.render({ canvasContext: g, viewport: vp, canvas: c } as never).promise;
      canvases.push(c);

      // Text items grouped into lines by baseline, left to right; positions converted to canvas pixels.
      const tc = await page.getTextContent();
      const rows = new Map<number, { x: number; w: number; s: string; size: number }[]>();
      for (const it of tc.items as { str: string; transform: number[]; width?: number }[]) {
        if (!it.str?.trim()) continue;
        const key = Math.round(it.transform[5] / 3) * 3;
        (rows.get(key) ?? rows.set(key, []).get(key)!).push({ x: it.transform[4], w: it.width ?? 0, s: it.str, size: Math.abs(it.transform[3]) || 10 });
      }
      const before = lines.length;
      [...rows.entries()].sort((a, b) => b[0] - a[0]).forEach(([baseline, r]) => {
        const size = Math.max(...r.map(c => c.size)) * scale, y = (base.height - baseline) * scale;
        const text = r.sort((a, b) => a.x - b.x).map(c => c.s).join(' ').replace(/\s+/g, ' ').trim();
        if (text) lines.push({ text, top: y - size, bottom: y + size * 0.35, page: p,
          left: Math.min(...r.map(c => c.x)) * scale, right: Math.max(...r.map(c => c.x + c.w)) * scale });
      });
      if (lines.slice(before).map(l => l.text).join('').replace(/\s/g, '').length < 20) {   // scanned page
        lines.splice(before); textless.push(p);
      }
    }

    const bills: PdfBill[] = [];
    for (const chunk of lines.length ? splitBills(lines) : []) {
      const byPage = new Map<number, Line[]>();
      chunk.lines.forEach(l => (byPage.get(l.page) ?? byPage.set(l.page, []).get(l.page)!).push(l));
      const parts = [...byPage.entries()].map(([p, ls]) => {
        const c = canvases[p - 1];
        // Just the bill: its own text block plus a margin (a bill on an A4 page doesn't come out tiny).
        const x0 = Math.max(0, Math.floor(Math.min(...ls.map(l => l.left ?? 0)) - MARGIN * 2));
        const x1 = Math.min(c.width, Math.ceil(Math.max(...ls.map(l => l.right ?? c.width)) + MARGIN * 2));
        return { canvas: c, x0, x1: Math.max(x1, x0 + 200),
          y0: Math.max(0, Math.floor(Math.min(...ls.map(l => l.top)) - MARGIN)), y1: Math.min(c.height, Math.ceil(Math.max(...ls.map(l => l.bottom)) + MARGIN)) };
      });
      bills.push({ image: await crop(parts), text: chunk.lines.map(l => l.text).join('\n'), page: chunk.lines[0].page });
    }
    for (const p of textless) bills.push({ image: await toBlob(canvases[p - 1]), text: '', page: p });
    bills.sort((a, b) => a.page - b.page);
    return { bills, pages: doc.numPages, scanned: textless.length === n };
  } finally { await task.destroy(); }
}

export const isPdf = (f: Blob) => f.type === 'application/pdf' || (f as File).name?.toLowerCase().endsWith('.pdf');

/** Opens the file picker for a bill photo or PDF (Files app on iPhone, Finder on Mac). */
export function pickBillFile(): Promise<File | null> {
  return new Promise(resolve => {
    const input = document.createElement('input');
    input.type = 'file'; input.accept = 'image/*,application/pdf,.pdf';
    input.onchange = () => resolve(input.files?.[0] ?? null);
    input.oncancel = () => resolve(null);
    input.click();
  });
}
