import { useEffect, useRef, useState } from 'react';

const BOX_LABEL: Record<string, string> = { 'seller.pan': 'PAN', billNumber: 'Bill no.', date: 'Date', total: 'Total' };

/**
 * The bill photo, always visible while reviewing: scroll / pinch to zoom, drag to move, double-click to zoom or fit,
 * R to rotate. "Fields" shows where PAN, bill no., date and total were found (fieldBoxes, 0–1000 scale).
 * `focus` zooms to one of those fields.
 */
export default function PhotoViewer({ src, boxes, focus, title }: {
  src: string; boxes?: Record<string, number[]> | null; focus?: { key: string; n: number } | null; title?: string;
}) {
  const [z, setZ] = useState(1), [rot, setRot] = useState(0), [pos, setPos] = useState({ x: 0, y: 0 });
  const [showBoxes, setShowBoxes] = useState(false);
  const stage = useRef<HTMLDivElement>(null), img = useRef<HTMLImageElement>(null);
  const drag = useRef<{ x: number; y: number; px: number; py: number } | null>(null);
  const pinch = useRef<{ d: number; z: number } | null>(null);
  const clamp = (v: number) => Math.min(8, Math.max(0.5, v));
  const fit = () => { setZ(1); setPos({ x: 0, y: 0 }); };

  useEffect(() => { fit(); setRot(0); }, [src]);
  // Zoom to a field's box.
  useEffect(() => {
    const b = focus && boxes?.[focus.key];
    if (!b || !img.current || !stage.current) return;
    setShowBoxes(true); setRot(0);
    const iw = img.current.clientWidth, ih = img.current.clientHeight;
    const [y0, x0, y1, x1] = b.map(v => v / 1000);
    const bw = Math.max(0.08, x1 - x0) * iw, bh = Math.max(0.04, y1 - y0) * ih;
    const nz = clamp(Math.min(stage.current.clientWidth / (bw * 1.8), stage.current.clientHeight / (bh * 3)));
    const cx = ((x0 + x1) / 2 - 0.5) * iw, cy = ((y0 + y1) / 2 - 0.5) * ih;
    setZ(nz); setPos({ x: -cx * nz, y: -cy * nz });
  }, [focus, boxes]);

  const dist = (t: React.TouchList) => Math.hypot(t[0].clientX - t[1].clientX, t[0].clientY - t[1].clientY);
  const tool = 'grid h-8 min-w-8 place-items-center rounded-md px-2 text-sm font-semibold text-[#e9e6e1] hover:bg-white/10';
  return (
    <section className="flex h-full min-h-0 flex-col bg-[#262523] text-[#e9e6e1]" aria-label="Bill photo">
      <div className="flex flex-none items-center gap-1 bg-[#1c1b1a] px-3 py-2">
        <span className="mr-auto truncate text-xs text-[#b9b4ad]">{title ?? 'Photo'}</span>
        <button type="button" className={tool} onClick={() => setZ(clamp(z / 1.25))} aria-label="Zoom out">−</button>
        <button type="button" className={tool + ' w-14'} onClick={fit} title="Fit">{Math.round(z * 100)}%</button>
        <button type="button" className={tool} onClick={() => setZ(clamp(z * 1.25))} aria-label="Zoom in">+</button>
        <button type="button" className={tool} onClick={() => setRot((rot + 90) % 360)} aria-label="Rotate 90°" title="Rotate (R)">⟳</button>
        {boxes && Object.keys(boxes).length > 0 && (
          <button type="button" className={`${tool} ${showBoxes ? 'bg-white/15' : ''}`} aria-pressed={showBoxes} onClick={() => setShowBoxes(!showBoxes)}
            title="Show where PAN, bill no., date and total were found">Fields</button>
        )}
      </div>
      <div ref={stage} tabIndex={0} aria-label="Photo. Scroll to zoom, drag to move, double-click to zoom in or fit."
        className="relative min-h-0 flex-1 cursor-grab touch-none overflow-hidden outline-none focus-visible:outline-2 focus-visible:outline-[#8fb5a2]"
        onWheel={e => setZ(clamp(z * (e.deltaY < 0 ? 1.12 : 1 / 1.12)))}
        onDoubleClick={() => (z > 1.05 ? fit() : setZ(2.5))}
        onKeyDown={e => { if (e.key === 'r' || e.key === 'R') setRot((rot + 90) % 360); if (e.key === '+' || e.key === '=') setZ(clamp(z * 1.25)); if (e.key === '-') setZ(clamp(z / 1.25)); if (e.key === '0') fit(); }}
        onPointerDown={e => { (e.currentTarget as HTMLElement).setPointerCapture?.(e.pointerId); drag.current = { x: e.clientX, y: e.clientY, px: pos.x, py: pos.y }; }}
        onPointerMove={e => { if (drag.current && !pinch.current) setPos({ x: drag.current.px + e.clientX - drag.current.x, y: drag.current.py + e.clientY - drag.current.y }); }}
        onPointerUp={() => { drag.current = null; }}
        onTouchStart={e => { if (e.touches.length === 2) pinch.current = { d: dist(e.touches), z }; }}
        onTouchMove={e => { if (e.touches.length === 2 && pinch.current) setZ(clamp(pinch.current.z * dist(e.touches) / pinch.current.d)); }}
        onTouchEnd={e => { if (e.touches.length < 2) pinch.current = null; }}>
        <div className="absolute left-1/2 top-1/2" style={{ transform: `translate(-50%, -50%) translate(${pos.x}px, ${pos.y}px) scale(${z}) rotate(${rot}deg)`, transition: drag.current ? 'none' : 'transform .12s' }}>
          <div className="relative">
            <img ref={img} src={src} alt="Bill photo" draggable={false} className="block max-h-[calc(100vh-12rem)] max-w-[min(90vw,900px)] select-none object-contain lg:max-w-[calc(100vw-60rem)]" />
            {showBoxes && boxes && Object.entries(boxes).map(([k, b]) => b?.length === 4 && (
              <div key={k} className={`pointer-events-none absolute rounded-sm border-2 ${focus?.key === k ? 'border-amber-400 bg-amber-300/25' : 'border-emerald-400 bg-emerald-300/15'}`}
                style={{ top: `${b[0] / 10}%`, left: `${b[1] / 10}%`, height: `${(b[2] - b[0]) / 10}%`, width: `${(b[3] - b[1]) / 10}%` }}>
                <span className="absolute -top-5 left-0 whitespace-nowrap rounded bg-black/75 px-1 text-[10px] font-bold">{BOX_LABEL[k] ?? k}</span>
              </div>
            ))}
          </div>
        </div>
      </div>
    </section>
  );
}
