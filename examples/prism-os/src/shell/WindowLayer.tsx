import React, { useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import {
  SPRING_PRESETS,
  VIEWPORT_SAFE_AREA,
  Z_LAYERS,
  type AppId,
  type AppWindowProps,
  type SnapZone,
  useOSStore,
  useSceneStore,
} from '@/contracts';
import { GlassWindow } from './GlassWindow';

interface WindowLayerProps {
  renderApp: (appId: AppId, props: AppWindowProps) => React.ReactNode;
}

export function WindowLayer({ renderApp }: WindowLayerProps) {
  const booted = useOSStore((s) => s.booted);
  const windows = useOSStore((s) => s.windows);
  const activeWorkspace = useOSStore((s) => s.activeWorkspace);
  const focusedWindowId = useOSStore((s) => s.focusedWindowId);
  const missionControlOpen = useOSStore((s) => s.missionControlOpen);
  const setMissionControl = useOSStore((s) => s.setMissionControl);
  const focusWindow = useOSStore((s) => s.focusWindow);
  const restoreWindow = useOSStore((s) => s.restoreWindow);
  const setWorkspace = useOSStore((s) => s.setWorkspace);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);

  const [snapPreview, setSnapPreview] = useState<SnapZone>('none');

  if (!booted) return null;

  const workspaceWindows = windows.filter((w) => w.workspace === activeWorkspace);

  return (
    <>
      {/* Optical luminous snap preview ghost */}
      <AnimatePresence>
        {snapPreview !== 'none' && !missionControlOpen && (
          <motion.div
            key="snap-ghost"
            initial={{ opacity: 0, scale: 0.96 }}
            animate={{ opacity: 1, scale: 1 }}
            exit={{ opacity: 0 }}
            transition={{ duration: 0.16 }}
            className="pointer-events-none fixed rounded-2xl border-2 border-[#5CE1E6]/70 bg-[#5CE1E6]/10 shadow-[0_0_40px_rgba(92,225,230,0.3)] backdrop-blur-md"
            style={{
              zIndex: Z_LAYERS.windows - 1,
              top: VIEWPORT_SAFE_AREA.topBarHeight + 10,
              bottom: VIEWPORT_SAFE_AREA.dockReservedHeight + 10,
              left:
                snapPreview === 'right'
                  ? 'calc(50% + 6px)'
                  : VIEWPORT_SAFE_AREA.edgeMargin,
              right:
                snapPreview === 'left'
                  ? 'calc(50% + 6px)'
                  : VIEWPORT_SAFE_AREA.edgeMargin,
            }}
          />
        )}
      </AnimatePresence>

      {/* Active Desktop Glass Windows */}
      {!missionControlOpen && (
        <div
          className="pointer-events-none fixed inset-0"
          style={{ zIndex: Z_LAYERS.windows }}
        >
          <AnimatePresence>
            {workspaceWindows.map((win) => {
              const isFocused = win.id === focusedWindowId && !win.minimized;
              return (
                <GlassWindow
                  key={win.id}
                  win={win}
                  isFocused={isFocused}
                  onSnapPreview={setSnapPreview}
                >
                  {renderApp(win.appId, { windowId: win.id, isFocused })}
                </GlassWindow>
              );
            })}
          </AnimatePresence>
        </div>
      )}

      {/* 3D Spatial Mission Control (Fanned 3D Perspective Exposé) */}
      <AnimatePresence>
        {missionControlOpen && (
          <motion.div
            key="mission-control"
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            onClick={() => setMissionControl(false)}
            className="fixed inset-0 flex flex-col items-center justify-center bg-[#060913]/52 px-10 backdrop-blur-md"
            style={{ zIndex: Z_LAYERS.missionControl, perspective: 1500 }}
          >
            <div className="mb-8 text-center">
              <p className="font-display text-xs tracking-[0.32em] text-[#5CE1E6]">
                SPATIAL MISSION CONTROL
              </p>
              <h2 className="mt-1 font-display text-2xl font-semibold text-[#EBF4FF]">
                3D 空间窗口总览（共 {windows.length} 个活动窗口）
              </h2>
            </div>

            {windows.length === 0 ? (
              <div className="rounded-2xl border border-white/15 bg-[#0E1525]/70 px-8 py-6 text-sm text-[#EBF4FF]/70 backdrop-blur-xl">
                当前没有打开的窗口，点击底部 Dock 启动应用。
              </div>
            ) : (
              <div className="flex max-w-6xl flex-wrap items-center justify-center gap-6">
                {windows.map((win, idx) => {
                  const mid = (windows.length - 1) / 2;
                  const offset = idx - mid;
                  const rotateY = Math.max(-24, Math.min(24, offset * -10));
                  const translateZ = -Math.abs(offset) * 32;

                  return (
                    <motion.button
                      key={win.id}
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        setWorkspace(win.workspace);
                        if (win.minimized) restoreWindow(win.id);
                        focusWindow(win.id);
                        setMissionControl(false);
                        triggerPulse(0.85);
                      }}
                      initial={{ opacity: 0, y: 40, rotateY: rotateY * 1.4, scale: 0.85 }}
                      animate={{
                        opacity: 1,
                        y: 0,
                        rotateY,
                        z: translateZ,
                        scale: 1,
                      }}
                      whileHover={{
                        scale: 1.07,
                        rotateY: 0,
                        y: -10,
                        boxShadow: `0 25px 60px -10px ${win.accentColor}55`,
                      }}
                      transition={SPRING_PRESETS.mission}
                      className="prism-glass group flex h-48 w-72 flex-col overflow-hidden rounded-2xl text-left"
                      style={{
                        borderColor: `${win.accentColor}66`,
                      }}
                    >
                      <div
                        className="h-[2px] w-full"
                        style={{ backgroundColor: win.accentColor }}
                      />
                      <div className="flex items-center justify-between border-b border-white/10 bg-white/[0.04] px-3.5 py-2">
                        <span className="truncate font-display text-xs font-semibold text-[#EBF4FF]">
                          {win.title}
                        </span>
                        <span className="rounded-full bg-white/10 px-2 py-0.5 font-mono-tabular text-[10px] text-[#5CE1E6]">
                          空间 {win.workspace}
                        </span>
                      </div>
                      <div className="flex flex-1 flex-col justify-between p-4">
                        <div className="flex items-center gap-2 text-xs text-[#EBF4FF]/65">
                          <span
                            className="h-2 w-2 rounded-full"
                            style={{ backgroundColor: win.accentColor }}
                          />
                          <span>
                            {win.minimized
                              ? '已最小化'
                              : win.maximized
                                ? '全屏视图'
                                : `${Math.round(win.rect.width)} × ${Math.round(win.rect.height)}`}
                          </span>
                        </div>
                        <div className="text-[11px] tracking-wide text-[#5CE1E6] opacity-80 transition group-hover:opacity-100">
                          点击聚焦并切入此空间 →
                        </div>
                      </div>
                    </motion.button>
                  );
                })}
              </div>
            )}
          </motion.div>
        )}
      </AnimatePresence>
    </>
  );
}
