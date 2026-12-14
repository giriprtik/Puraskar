import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';

/**
 * A bill image you can zoom into: tap/click it (or "Zoom") to open it full screen, then pinch, scroll or use
 * + / − to zoom and drag to move around. Double-click/tap toggles 1× ↔ 2.5×. Esc or ✕ closes.
 */
export default function ZoomImage({ src, alt, className }: { src: string; alt: string; className?: string }) {
  const [open, setOpen] = useState(false);
  return (
    <div className={`relative ${className ?? ''}`}>
      <button type="button" onClick={() => setOpen(true)} className="block w-full cursor-zoom-in" aria-label="Zoom into the bill">
        <img src={src} alt={alt} className="max-h-[inherit] w-full rounded-2xl border border-line bg-card object-contain" style={{ maxHeight: 'inherit' }} />
      </button>
      <button type="button" onClick={() => setOpen(true)} className="absolute right-2 top-2 rounded-full bg-black/65 px-3 py-1.5 text-xs font-bold text-white">🔍 Zoom</button>
      {open && createPortal(<Viewer src={src} alt={alt} onClose={() => setOpen(false)} />, document.body)}
    </div>
  );
}

function Viewer({ src, alt, onClose }: { src: string; alt: string; onClose: () => void }) {
  const [z, setZ] = useState(1);
  const [pos, setPos] = useState({ x: 0, y: 0 });
  const drag = useRef<{ x: number; y: number; px: number; py: number } | null>(null);
  const pinch = useRef<{ d: number; z: number } | null>(null);
  const clamp = (v: number) => Math.min(6, Math.max(1, v));
  const zoom = (v: number) => { const n = clamp(v); setZ(n); if (n === 1) setPos({ x: 0, y: 0 }); };

  useEffect(() => {
    const k = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); if (e.key === '+' || e.key === '=') zoom(z * 1.4); if (e.key === '-') zoom(z / 1.4); };
    addEventListener('keydown', k); document.body.style.overflow = 'hidden';
    return () => { removeEventListener('keydown', k); document.body.style.overflow = ''; };
  });

  const dist = (t: React.TouchList) => Math.hypot(t[0].clientX - t[1].clientX, t[0].clientY - t[1].clientY);
  return (
    <div role="dialog" aria-modal="true" aria-label="Bill, zoomed" className="fixed inset-0 z-[80] flex flex-col bg-black/95 text-white">
      <div className="flex items-center justify-between gap-2 px-4 pb-2 pt-[calc(10px+env(safe-area-inset-top))]">
        <span className="text-sm text-white/70">{Math.round(z * 100)}% · drag to move</span>
        <div className="flex gap-2">
          <button className="size-10 rounded-full bg-white/15 text-xl font-bold" onClick={() => zoom(z / 1.4)} aria-label="Zoom out">−</button>
          <button className="size-10 rounded-full bg-white/15 text-xl font-bold" onClick={() => zoom(z * 1.4)} aria-label="Zoom in">+</button>
          <button className="rounded-full bg-white/15 px-3 text-sm font-bold" onClick={() => zoom(1)}>Fit</button>
          <button className="size-10 rounded-full bg-white text-lg font-bold text-black" onClick={onClose} aria-label="Close">✕</button>
        </div>
      </div>
      <div className="relative min-h-0 flex-1 touch-none overflow-hidden"
        onWheel={e => zoom(z * (e.deltaY < 0 ? 1.15 : 1 / 1.15))}
        onDoubleClick={() => zoom(z > 1 ? 1 : 2.5)}
        onPointerDown={e => { (e.target as HTMLElement).setPointerCapture?.(e.pointerId); drag.current = { x: e.clientX, y: e.clientY, px: pos.x, py: pos.y }; }}
        onPointerMove={e => { if (drag.current && !pinch.current && z > 1) setPos({ x: drag.current.px + e.clientX - drag.current.x, y: drag.current.py + e.clientY - drag.current.y }); }}
        onPointerUp={() => { drag.current = null; }}
        onTouchStart={e => { if (e.touches.length === 2) pinch.current = { d: dist(e.touches), z }; }}
        onTouchMove={e => { if (e.touches.length === 2 && pinch.current) zoom(pinch.current.z * dist(e.touches) / pinch.current.d); }}
        onTouchEnd={e => { if (e.touches.length < 2) pinch.current = null; }}>
        <img src={src} alt={alt} draggable={false}
          className={`absolute inset-0 m-auto max-h-full max-w-full select-none object-contain ${z > 1 ? 'cursor-grab' : ''}`}
          style={{ transform: `translate(${pos.x}px, ${pos.y}px) scale(${z})`, transition: drag.current ? 'none' : 'transform .08s' }} />
      </div>
    </div>
  );
}
