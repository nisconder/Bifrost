import { useEffect, useState } from 'react';
import { motion } from 'framer-motion';
import {
  LayoutGrid,
  Search,
  Sparkles,
  Volume2,
  VolumeX,
  Compass,
} from 'lucide-react';
import {
  LIGHTING_PRESETS,
  SPRING_PRESETS,
  Z_LAYERS,
  type AppId,
  type WorkspaceId,
  useOSStore,
  useSceneStore,
} from '@/contracts';

export function TopBar() {
  const booted = useOSStore((s) => s.booted);
  const windows = useOSStore((s) => s.windows);
  const activeWorkspace = useOSStore((s) => s.activeWorkspace);
  const setWorkspace = useOSStore((s) => s.setWorkspace);
  const missionControlOpen = useOSStore((s) => s.missionControlOpen);
  const toggleMissionControl = useOSStore((s) => s.toggleMissionControl);
  const toggleSpotlight = useOSStore((s) => s.toggleSpotlight);
  const openApp = useOSStore((s) => s.openApp);
  const focusWindow = useOSStore((s) => s.focusWindow);
  const restoreWindow = useOSStore((s) => s.restoreWindow);

  const lighting = useSceneStore((s) => s.lighting);
  const telemetry = useSceneStore((s) => s.telemetry);
  const audio = useSceneStore((s) => s.audio);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);

  const [clock, setClock] = useState(() =>
    new Date().toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' }),
  );

  useEffect(() => {
    const id = window.setInterval(() => {
      setClock(
        new Date().toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' }),
      );
    }, 10000);
    return () => window.clearInterval(id);
  }, []);

  if (!booted) return null;

  const preset = LIGHTING_PRESETS[lighting.preset];

  const openOrFocusSingle = (appId: AppId) => {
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
    <motion.header
      initial={{ y: -48, opacity: 0 }}
      animate={{ y: 0, opacity: 1 }}
      transition={SPRING_PRESETS.boot}
      className="fixed top-0 left-0 right-0 flex h-[42px] items-center justify-between border-b border-white/10 bg-[#080D1A]/65 px-4 backdrop-blur-2xl"
      style={{ zIndex: Z_LAYERS.topBar }}
    >
      {/* Left: Brand + Workspace Switcher */}
      <div className="flex items-center gap-3">
        <button
          type="button"
          onClick={() => {
            triggerPulse(0.9);
            openOrFocusSingle('about');
          }}
          className="flex items-center gap-2 rounded-lg px-2 py-1 text-xs font-semibold tracking-[0.16em] text-[#EBF4FF] transition hover:bg-white/10"
        >
          <Compass className="h-3.5 w-3.5 text-[#5CE1E6]" />
          <span className="font-display">PRISM OS</span>
        </button>

        <div className="h-3.5 w-[1px] bg-white/15" />

        {/* 3 Spatial Workspaces */}
        <div className="flex items-center gap-1 rounded-full border border-white/10 bg-white/[0.04] p-0.5">
          {([1, 2, 3] as WorkspaceId[]).map((ws) => {
            const active = activeWorkspace === ws;
            return (
              <button
                key={ws}
                type="button"
                onClick={() => {
                  setWorkspace(ws);
                  triggerPulse(0.6);
                }}
                className={`relative rounded-full px-2.5 py-0.5 text-[11px] font-medium transition ${
                  active ? 'text-[#070A12]' : 'text-[#EBF4FF]/65 hover:text-[#EBF4FF]'
                }`}
              >
                {active && (
                  <motion.span
                    layoutId="prism-ws-pill"
                    transition={SPRING_PRESETS.dock}
                    className="absolute inset-0 rounded-full bg-[#5CE1E6] shadow-[0_0_12px_rgba(92,225,230,0.65)]"
                  />
                )}
                <span className="relative z-10">空间 {ws}</span>
              </button>
            );
          })}
        </div>
      </div>

      {/* Center: Quick Spotlight & Mission Control Triggers */}
      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={toggleSpotlight}
          className="flex items-center gap-2 rounded-full border border-white/10 bg-white/[0.05] px-3 py-1 text-[11px] text-[#EBF4FF]/75 transition hover:border-[#5CE1E6]/45 hover:bg-white/10 hover:text-[#EBF4FF]"
        >
          <Search className="h-3 w-3 text-[#5CE1E6]" />
          <span>全局检索</span>
          <kbd className="rounded bg-white/10 px-1.5 py-0.2 font-mono-tabular text-[10px] text-[#EBF4FF]/70">
            Ctrl+K
          </kbd>
        </button>

        <button
          type="button"
          onClick={() => {
            toggleMissionControl();
            triggerPulse(0.8);
          }}
          className={`flex items-center gap-1.5 rounded-full border px-3 py-1 text-[11px] font-medium transition ${
            missionControlOpen
              ? 'border-[#FFB86C]/70 bg-[#FFB86C]/20 text-[#FFB86C] shadow-[0_0_16px_rgba(255,184,108,0.35)]'
              : 'border-white/10 bg-white/[0.05] text-[#EBF4FF]/75 hover:border-white/25 hover:text-[#EBF4FF]'
          }`}
        >
          <LayoutGrid className="h-3 w-3" />
          <span>3D 空间总览</span>
        </button>
      </div>

      {/* Right: Optical Preset Indicator, FPS Telemetry, Audio & Clock */}
      <div className="flex items-center gap-3 text-[11px]">
        <button
          type="button"
          onClick={() => openOrFocusSingle('lighting')}
          className="hidden items-center gap-1.5 rounded-full border border-white/10 bg-white/[0.04] px-2.5 py-0.5 text-[#EBF4FF]/80 transition hover:border-[#5CE1E6]/45 sm:flex"
        >
          <Sparkles className="h-3 w-3" style={{ color: preset.primaryLight }} />
          <span>{preset.label}</span>
        </button>

        <button
          type="button"
          onClick={() => openOrFocusSingle('sonic')}
          className="flex items-center gap-1 rounded-full border border-white/10 bg-white/[0.04] px-2 py-0.5 text-[#EBF4FF]/75 transition hover:border-[#A78BFA]/50"
          title="声光谐振合成器"
          aria-label="声光谐振合成器"
        >
          {audio.playing ? (
            <Volume2 className="h-3.5 w-3.5 text-[#A78BFA]" />
          ) : (
            <VolumeX className="h-3.5 w-3.5 text-[#EBF4FF]/45" />
          )}
        </button>

        <span className="hidden font-mono-tabular text-[#5CE1E6]/90 md:inline">
          {telemetry.fps} FPS
        </span>

        <span className="font-mono-tabular font-medium text-[#EBF4FF]">{clock}</span>
      </div>
    </motion.header>
  );
}
