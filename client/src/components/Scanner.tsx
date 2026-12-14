import { useEffect, useRef, useState } from 'react';
import { advise, analyzeFrame, toGray, type Box } from '../lib/scanQuality';
import { takePhoto } from '../lib/camera';
import { pickBillFile } from '../lib/pdf';

/** On-screen frame the bill should fill (fractions of the video area). */
const GUIDE: Box = { x0: 0.07, y0: 0.08, x1: 0.93, y1: 0.85 };
const SMALL_W = 160, GOOD_FRAMES = 4, TICK_MS = 220;

/**
 * Live bill scanner: camera preview with a frame, one alignment instruction at a time,
 * and auto-capture once the bill is lit, framed, straight, steady and sharp.
 * Falls back to the system camera / photo picker when live video isn't available.
 */
/** The on-screen guide in video coordinates (the preview is object-cover, so it's cropped). */
function guideInVideo(v: HTMLVideoElement): Box {
  const cw = v.clientWidth, ch = v.clientHeight, vw = v.videoWidth, vh = v.videoHeight;
  if (!cw || !ch || !vw || !vh) return GUIDE;
  const scale = Math.max(cw / vw, ch / vh), offX = (vw - cw / scale) / 2, offY = (vh - ch / scale) / 2;
  const fx = (x: number) => (offX + (x * cw) / scale) / vw, fy = (y: number) => (offY + (y * ch) / scale) / vh;
  return { x0: fx(GUIDE.x0), y0: fy(GUIDE.y0), x1: fx(GUIDE.x1), y1: fy(GUIDE.y1) };
}

export default function Scanner({ onCapture, onCancel }: { onCapture: (b: Blob, checked: boolean) => void; onCancel: () => void }) {
  const video = useRef<HTMLVideoElement>(null);
  const stream = useRef<MediaStream | null>(null);
  const [msg, setMsg] = useState('Starting the camera…');
  const [ok, setOk] = useState(false);
  const [good, setGood] = useState(0);
  const [failed, setFailed] = useState(false);
  const [torch, setTorch] = useState<boolean | null>(null);
  const done = useRef(false);

  useEffect(() => {
    let timer: number | undefined, prev: Uint8Array | undefined, streak = 0;
    const small = document.createElement('canvas'), sctx = small.getContext('2d', { willReadFrequently: true })!;
    (async () => {
      try {
        const s = await navigator.mediaDevices.getUserMedia({ audio: false, video: { facingMode: { ideal: 'environment' }, width: { ideal: 1920 }, height: { ideal: 1440 } } });
        stream.current = s;
        const v = video.current!; v.srcObject = s; await v.play();
        const caps = (s.getVideoTracks()[0].getCapabilities?.() ?? {}) as { torch?: boolean };
        if (caps.torch) setTorch(false);
        const tick = () => {
          if (done.current || !v.videoWidth) { timer = window.setTimeout(tick, TICK_MS); return; }
          const h = Math.round(SMALL_W * v.videoHeight / v.videoWidth);
          small.width = SMALL_W; small.height = h;
          sctx.drawImage(v, 0, 0, SMALL_W, h);
          const g = toGray(sctx.getImageData(0, 0, SMALL_W, h).data, SMALL_W, h);
          const stats = analyzeFrame(g, SMALL_W, h, prev); prev = g;
          const a = advise(stats, guideInVideo(v));
          streak = a.ok ? streak + 1 : 0;
          setMsg(a.ok ? (streak >= GOOD_FRAMES ? 'Got it' : 'Hold still…') : a.msg); setOk(a.ok); setGood(streak);
          if (streak >= GOOD_FRAMES) { capture(stats.box); return; }
          timer = window.setTimeout(tick, TICK_MS);
        };
        tick();
      } catch {
        setFailed(true);
        setMsg('Live camera isn\'t available here. Use the camera button below.');
      }
    })();
    return () => { clearTimeout(timer); stream.current?.getTracks().forEach(t => t.stop()); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  /** Full-resolution still, cropped to the bill (with a small margin) so OCR sees only the paper. */
  function capture(box: Box | null) {
    const v = video.current; if (!v || done.current) return;
    done.current = true;
    navigator.vibrate?.(40);
    const m = 0.03, b = box ?? guideInVideo(v);
    const x0 = Math.max(0, b.x0 - m), y0 = Math.max(0, b.y0 - m), x1 = Math.min(1, b.x1 + m), y1 = Math.min(1, b.y1 + m);
    const c = document.createElement('canvas');
    c.width = Math.round((x1 - x0) * v.videoWidth); c.height = Math.round((y1 - y0) * v.videoHeight);
    c.getContext('2d')!.drawImage(v, x0 * v.videoWidth, y0 * v.videoHeight, c.width, c.height, 0, 0, c.width, c.height);
    c.toBlob(blob => { stream.current?.getTracks().forEach(t => t.stop()); if (blob) onCapture(blob, !!box); }, 'image/jpeg', 0.92);
  }

  async function fallback(source: 'camera' | 'library') {
    const b = await (source === 'library' ? pickBillFile() : takePhoto(source)).catch(() => null);
    if (b) { done.current = true; stream.current?.getTracks().forEach(t => t.stop()); onCapture(b, false); }
  }

  async function toggleTorch() {
    const t = stream.current?.getVideoTracks()[0]; if (!t) return;
    try { await t.applyConstraints({ advanced: [{ torch: !torch } as MediaTrackConstraintSet] }); setTorch(!torch); } catch { /* not supported */ }
  }

  return (
    <div className="fixed inset-0 z-50 flex flex-col bg-black text-white">
      <div className="relative min-h-0 flex-1 overflow-hidden">
        <video ref={video} playsInline muted autoPlay className="absolute inset-0 size-full object-cover" />
        {/* Frame guide */}
        <div className={`pointer-events-none absolute rounded-xl border-2 transition-colors ${ok ? 'border-green-400' : 'border-white/80'}`}
          style={{ left: `${GUIDE.x0 * 100}%`, top: `${GUIDE.y0 * 100}%`, right: `${(1 - GUIDE.x1) * 100}%`, bottom: `${(1 - GUIDE.y1) * 100}%`, boxShadow: '0 0 0 9999px rgba(0,0,0,.35)' }} />
        <div className="absolute inset-x-3 top-[calc(12px+env(safe-area-inset-top))] flex items-start justify-between gap-2">
          <button onClick={onCancel} className="rounded-full bg-black/60 px-4 py-2 text-sm font-bold">Cancel</button>
          {torch !== null && <button onClick={toggleTorch} className="rounded-full bg-black/60 px-4 py-2 text-sm font-bold">{torch ? 'Torch off' : 'Torch on'}</button>}
        </div>
        <p role="status" aria-live="polite"
          className={`absolute inset-x-4 bottom-4 mx-auto max-w-sm rounded-2xl px-4 py-3 text-center text-base font-bold ${ok ? 'bg-green-600' : 'bg-black/75'}`}>
          {msg}
          {ok && <span className="mt-2 block h-1.5 overflow-hidden rounded-full bg-white/30"><span className="block h-full bg-white transition-[width]" style={{ width: `${Math.min(100, (good / GOOD_FRAMES) * 100)}%` }} /></span>}
        </p>
      </div>
      <div className="flex items-center justify-around gap-3 px-4 pb-[calc(16px+env(safe-area-inset-bottom))] pt-4">
        <button onClick={() => fallback('library')} className="min-h-12 rounded-full bg-white/15 px-4 text-sm font-bold">Photo / PDF</button>
        <button aria-label="Take photo now" onClick={() => (failed ? fallback('camera') : capture(null))}
          className="grid size-[72px] shrink-0 place-items-center rounded-full border-4 border-white"><span className="size-14 rounded-full bg-white" /></button>
        <span className="w-[72px] text-center text-xs text-white/70">{failed ? '' : 'Auto-captures when aligned'}</span>
      </div>
    </div>
  );
}
