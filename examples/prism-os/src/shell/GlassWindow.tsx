import React, { useRef, useState } from 'react';
import { motion } from 'framer-motion';
import { Maximize2, Minimize2, Minus, X, Columns2 } from 'lucide-react';
import {
  APP_MANIFESTS,
  SPRING_PRESETS,
  type SnapZone,
  type WindowState,
  useOSStore,
  useSceneStore,
} from '@/contracts';

interface GlassWindowProps {
  win: WindowState;
  isFocused: boolean;
  onSnapPreview: (zone: SnapZone) => void;
  children: React.ReactNode;
}

type ResizeDir = 'n' | 's' | 'e' | 'w' | 'ne' | 'nw' | 'se' | 'sw';

const DRAG_THRESHOLD_PX = 4;

export function GlassWindow({
  win,
  isFocused,
  onSnapPreview,
  children,
}: GlassWindowProps) {
  const focusWindow = useOSStore((s) => s.focusWindow);
  const closeWindow = useOSStore((s) => s.closeWindow);
  const moveWindow = useOSStore((s) => s.moveWindow);
  const resizeWindow = useOSStore((s) => s.resizeWindow);
  const toggleMinimize = useOSStore((s) => s.toggleMinimize);
  const toggleMaximize = useOSStore((s) => s.toggleMaximize);
  const snapWindow = useOSStore((s) => s.snapWindow);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);

  const cardRef = useRef<HTMLDivElement>(null);
  const [dragTilt, setDragTilt] = useState({ rx: 0, ry: 0 });
  const [dragging, setDragging] = useState(false);

  const manifest = APP_MANIFESTS[win.appId];

  const handlePointerMoveCard = (e: React.PointerEvent<HTMLDivElement>) => {
    const el = cardRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    el.style.setProperty('--px', `${e.clientX - rect.left}px`);
    el.style.setProperty('--py', `${e.clientY - rect.top}px`);
  };

  const detectSnapZone = (clientX: number, clientY: number): SnapZone => {
    if (clientY <= 52) return 'maximize';
    if (clientX <= 26) return 'left';
    if (clientX >= window.innerWidth - 26) return 'right';
    return 'none';
  };

  const startDrag = (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0 || (e.target as HTMLElement).closest('button')) return;
    e.preventDefault();
    focusWindow(win.id);

    const startX = e.clientX;
    const startY = e.clientY;
    const startedMaximized = win.maximized || win.snapZone !== 'none';
    const restoredWidth = win.restoreRect?.width ?? manifest.defaultSize.width;
    const pointerRatioX = Math.max(
      0.1,
      Math.min(0.9, (startX - win.rect.x) / Math.max(1, win.rect.width)),
    );
    const originX = win.rect.x;
    const originY = win.rect.y;
    let lastX = startX;
    let lastY = startY;
    let didDrag = false;

    const onMove = (ev: PointerEvent) => {
      const dx = ev.clientX - startX;
      const dy = ev.clientY - startY;

      // Ignore sub-threshold pointer jitter so clicks & double-clicks never accidentally drag or un-maximize
      if (!didDrag) {
        if (Math.hypot(dx, dy) < DRAG_THRESHOLD_PX) return;
        didDrag = true;
        setDragging(true);
      }

      const vx = ev.clientX - lastX;
      const vy = ev.clientY - lastY;
      lastX = ev.clientX;
      lastY = ev.clientY;

      setDragTilt({
        ry: Math.max(-7, Math.min(7, vx * 0.42)),
        rx: Math.max(-5, Math.min(5, -vy * 0.3)),
      });

      const nextX = startedMaximized
        ? ev.clientX - restoredWidth * pointerRatioX
        : originX + dx;
      const nextY = startedMaximized
        ? ev.clientY - 20
        : originY + dy;

      moveWindow(win.id, nextX, nextY, {
        width: window.innerWidth,
        height: window.innerHeight,
      });

      onSnapPreview(detectSnapZone(ev.clientX, ev.clientY));
    };

    const onUp = (ev: PointerEvent) => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
      setDragging(false);
      setDragTilt({ rx: 0, ry: 0 });
      onSnapPreview('none');
      if (!didDrag) return;
      const zone = detectSnapZone(ev.clientX, ev.clientY);
      if (zone !== 'none') {
        snapWindow(win.id, zone, {
          width: window.innerWidth,
          height: window.innerHeight,
        });
        triggerPulse(0.5);
      }
    };

    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
  };

  const startResize = (dir: ResizeDir) => (e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.stopPropagation();
    focusWindow(win.id);

    const startX = e.clientX;
    const startY = e.clientY;
    const init = { ...win.rect };
    const minW = manifest.minSize.width;
    const minH = manifest.minSize.height;

    const onMove = (ev: PointerEvent) => {
      const dx = ev.clientX - startX;
      const dy = ev.clientY - startY;
      let { x, y, width, height } = init;

      if (dir.includes('e')) width = Math.max(minW, init.width + dx);
      if (dir.includes('s')) height = Math.max(minH, init.height + dy);
      if (dir.includes('w')) {
        const nextW = Math.max(minW, init.width - dx);
        x = init.x + (init.width - nextW);
        width = nextW;
      }
      if (dir.includes('n')) {
        const nextH = Math.max(minH, init.height - dy);
        y = init.y + (init.height - nextH);
        height = nextH;
      }

      resizeWindow(
        win.id,
        { x, y, width, height },
        { width: window.innerWidth, height: window.innerHeight },
      );
    };

    const onUp = () => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
    };

    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
  };

  return (
    <motion.div
      ref={cardRef}
      onPointerDown={() => {
        if (!isFocused) focusWindow(win.id);
      }}
      onPointerMove={handlePointerMoveCard}
      initial={{ opacity: 0, scale: 0.88, y: 26 }}
      animate={{
        opacity: win.minimized ? 0 : 1,
        scale: win.minimized ? 0.72 : 1,
        y: win.minimized ? 140 : 0,
        rotateX: dragTilt.rx,
        rotateY: dragTilt.ry,
      }}
      exit={{ opacity: 0, scale: 0.86, y: 20 }}
      transition={dragging ? { duration: 0.08 } : SPRING_PRESETS.window}
      style={{
        position: 'fixed',
        left: win.rect.x,
        top: win.rect.y,
        width: win.rect.width,
        height: win.rect.height,
        zIndex: win.zIndex,
        transformPerspective: 1200,
        pointerEvents: win.minimized ? 'none' : 'auto',
      }}
      className={`prism-glass prism-specular-rim flex flex-col overflow-hidden rounded-2xl transition-shadow ${
        isFocused ? 'prism-glass-focused' : ''
      }`}
    >
      {/* Top optical chromatic dispersion sheen line */}
      <div
        className="prism-dispersion-bar h-[2px] w-full shrink-0"
        style={{ opacity: isFocused ? 0.95 : 0.3 }}
      />

      {/* Window Titlebar */}
      <div
        onPointerDown={startDrag}
        onDoubleClick={(e) => {
          if ((e.target as HTMLElement).closest('button')) return;
          toggleMaximize(win.id, {
            width: window.innerWidth,
            height: window.innerHeight,
          });
        }}
        className="flex h-10 shrink-0 cursor-grab select-none items-center justify-between border-b border-white/10 bg-white/[0.03] px-3.5 active:cursor-grabbing"
      >
        <div className="flex items-center gap-2.5 overflow-hidden">
          <span
            className="h-2.5 w-2.5 shrink-0 rounded-full"
            style={{
              backgroundColor: win.accentColor,
              boxShadow: isFocused ? `0 0 12px ${win.accentColor}` : 'none',
            }}
          />
          <span className="truncate font-display text-xs font-semibold tracking-wider text-[#EBF4FF]">
            {win.title}
          </span>
        </div>

        <div className="flex items-center gap-1.5">
          <button
            type="button"
            title="左半屏贴靠"
            onClick={(e) => {
              e.stopPropagation();
              snapWindow(win.id, win.snapZone === 'left' ? 'right' : 'left', {
                width: window.innerWidth,
                height: window.innerHeight,
              });
            }}
            className="flex h-6 w-6 items-center justify-center rounded-md text-[#EBF4FF]/55 transition hover:bg-white/10 hover:text-[#5CE1E6]"
          >
            <Columns2 className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            title="最小化"
            onClick={(e) => {
              e.stopPropagation();
              toggleMinimize(win.id);
            }}
            className="flex h-6 w-6 items-center justify-center rounded-md text-[#EBF4FF]/65 transition hover:bg-white/10 hover:text-[#EBF4FF]"
          >
            <Minus className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            title={win.maximized ? '还原' : '最大化'}
            onClick={(e) => {
              e.stopPropagation();
              toggleMaximize(win.id, {
                width: window.innerWidth,
                height: window.innerHeight,
              });
            }}
            className="flex h-6 w-6 items-center justify-center rounded-md text-[#EBF4FF]/65 transition hover:bg-white/10 hover:text-[#FFB86C]"
          >
            {win.maximized ? (
              <Minimize2 className="h-3.5 w-3.5" />
            ) : (
              <Maximize2 className="h-3.5 w-3.5" />
            )}
          </button>
          <button
            type="button"
            title="关闭"
            onClick={(e) => {
              e.stopPropagation();
              closeWindow(win.id);
            }}
            className="flex h-6 w-6 items-center justify-center rounded-md text-[#EBF4FF]/65 transition hover:bg-rose-500/25 hover:text-rose-300"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* App Content Body */}
      <div className="relative min-h-0 min-w-0 flex-1 overflow-hidden">{children}</div>

      {/* 8-Direction Resize Handles (disabled when maximized) */}
      {!win.maximized && (
        <>
          <div onPointerDown={startResize('n')} className="absolute top-0 left-3 right-3 h-1.5 cursor-ns-resize" />
          <div onPointerDown={startResize('s')} className="absolute bottom-0 left-3 right-3 h-1.5 cursor-ns-resize" />
          <div onPointerDown={startResize('e')} className="absolute top-3 bottom-3 right-0 w-1.5 cursor-ew-resize" />
          <div onPointerDown={startResize('w')} className="absolute top-3 bottom-3 left-0 w-1.5 cursor-ew-resize" />
          <div onPointerDown={startResize('ne')} className="absolute top-0 right-0 h-3 w-3 cursor-nesw-resize" />
          <div onPointerDown={startResize('nw')} className="absolute top-0 left-0 h-3 w-3 cursor-nwse-resize" />
          <div onPointerDown={startResize('se')} className="absolute bottom-0 right-0 h-3.5 w-3.5 cursor-nwse-resize" />
          <div onPointerDown={startResize('sw')} className="absolute bottom-0 left-0 h-3.5 w-3.5 cursor-nesw-resize" />
        </>
      )}
    </motion.div>
  );
}
