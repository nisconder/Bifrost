import { useState } from 'react';
import { motion } from 'framer-motion';
import {
  Activity,
  AudioLines,
  Box,
  Compass,
  FolderOpen,
  Sparkles,
  Terminal,
} from 'lucide-react';
import {
  APP_LIST,
  SPRING_PRESETS,
  Z_LAYERS,
  type AppId,
  useOSStore,
  useSceneStore,
} from '@/contracts';

const ICON_MAP: Record<string, typeof Box> = {
  Box,
  Sparkles,
  AudioLines,
  Terminal,
  FolderOpen,
  Activity,
  Compass,
};

export function SpatialDock() {
  const booted = useOSStore((s) => s.booted);
  const windows = useOSStore((s) => s.windows);
  const focusedWindowId = useOSStore((s) => s.focusedWindowId);
  const openApp = useOSStore((s) => s.openApp);
  const restoreWindow = useOSStore((s) => s.restoreWindow);
  const focusWindow = useOSStore((s) => s.focusWindow);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);

  const [hoveredIdx, setHoveredIdx] = useState<number | null>(null);

  if (!booted) return null;

  const dockApps = APP_LIST.filter((app) => app.pinToDock);

  const handleDockClick = (appId: AppId) => {
    triggerPulse(0.75);
    const existing = windows.find((w) => w.appId === appId);
    if (existing) {
      if (existing.minimized) {
        restoreWindow(existing.id);
      } else {
        focusWindow(existing.id);
      }
      return;
    }
    openApp(appId, {
      viewport: { width: window.innerWidth, height: window.innerHeight },
    });
  };

  return (
    <div
      className="pointer-events-none fixed inset-x-0 bottom-4 flex justify-center"
      style={{ zIndex: Z_LAYERS.dock }}
    >
      <motion.nav
        aria-label="PRISM Spatial Dock"
        initial={{ y: 80, opacity: 0 }}
        animate={{ y: 0, opacity: 1 }}
        transition={{ delay: 0.12, ...SPRING_PRESETS.boot }}
        onMouseLeave={() => setHoveredIdx(null)}
        className="pointer-events-auto flex items-end gap-2.5 rounded-2xl border border-white/15 bg-[#0A1122]/78 px-4 py-2.5 shadow-[0_24px_60px_-10px_rgba(0,0,0,0.85),0_0_24px_-6px_rgba(92,225,230,0.28)] backdrop-blur-2xl"
      >
      {dockApps.map((app, idx) => {
        const Icon = ICON_MAP[app.icon] ?? Box;
        const appWindows = windows.filter((w) => w.appId === app.id);
        const isOpen = appWindows.length > 0;
        const isFocused = appWindows.some((w) => w.id === focusedWindowId && !w.minimized);

        // Cosine wave magnetic magnification
        let scale = 1;
        let liftY = 0;
        if (hoveredIdx !== null) {
          const dist = Math.abs(idx - hoveredIdx);
          if (dist === 0) {
            scale = 1.32;
            liftY = -10;
          } else if (dist === 1) {
            scale = 1.15;
            liftY = -4;
          } else if (dist === 2) {
            scale = 1.05;
            liftY = -1;
          }
        }

        return (
          <div
            key={app.id}
            className="relative flex flex-col items-center"
            onMouseEnter={() => setHoveredIdx(idx)}
          >
            {/* Floating glass tooltip */}
            {hoveredIdx === idx && (
              <motion.div
                initial={{ opacity: 0, y: 6, scale: 0.92 }}
                animate={{ opacity: 1, y: 0, scale: 1 }}
                exit={{ opacity: 0 }}
                className="pointer-events-none absolute -top-11 whitespace-nowrap rounded-lg border border-white/15 bg-[#0E1525]/92 px-2.5 py-1 text-[11px] font-medium text-[#EBF4FF] shadow-lg backdrop-blur-xl"
              >
                {app.shortTitle}
              </motion.div>
            )}

            <motion.button
              type="button"
              onClick={() => handleDockClick(app.id)}
              animate={{ scale, y: liftY }}
              whileTap={{ scale: scale * 0.92 }}
              transition={SPRING_PRESETS.dock}
              className="relative flex h-12 w-12 items-center justify-center rounded-xl border transition-colors"
              style={{
                background: isFocused
                  ? `linear-gradient(145deg, ${app.accentColor}38, rgba(14,21,37,0.88))`
                  : 'linear-gradient(145deg, rgba(255,255,255,0.11), rgba(14,21,37,0.75))',
                borderColor: isFocused
                  ? `${app.accentColor}99`
                  : 'rgba(235, 244, 255, 0.14)',
                boxShadow: isFocused
                  ? `0 0 22px -4px ${app.accentColor}88`
                  : '0 6px 18px rgba(0,0,0,0.45)',
              }}
              aria-label={app.title}
            >
              <Icon
                className="h-5 w-5 transition-transform"
                style={{ color: isOpen ? app.accentColor : '#EBF4FF' }}
              />
            </motion.button>

            {/* Luminous active app orb */}
            <div className="mt-1.5 flex h-1.5 items-center justify-center">
              {isOpen && (
                <motion.span
                  layoutId={`dock-orb-${app.id}`}
                  className="h-1.5 w-1.5 rounded-full"
                  style={{
                    backgroundColor: app.accentColor,
                    boxShadow: `0 0 10px ${app.accentColor}`,
                  }}
                />
              )}
            </div>
          </div>
        );
      })}
      </motion.nav>
    </div>
  );
}
