import { Suspense } from 'react';
import { Canvas } from '@react-three/fiber';
import { OrbitControls } from '@react-three/drei';
import * as THREE from 'three';
import { Expand, RotateCw, Sparkles, Layers } from 'lucide-react';
import {
  LIGHTING_PRESETS,
  STUDIO_MODELS,
  type AppWindowProps,
  type StudioMaterialMode,
  type StudioModelId,
  useOSStore,
  useSceneStore,
} from '@/contracts';
import { StudioSculpture } from '@/scene/models/StudioSculptures';

const MODEL_IDS: StudioModelId[] = ['astrolabe', 'helios', 'vessel', 'reactor'];
const MATERIAL_MODES: { id: StudioMaterialMode; label: string }[] = [
  { id: 'crystal', label: '折射水晶' },
  { id: 'titanium', label: '阳极钛金' },
  { id: 'wireframe', label: '精密线框' },
  { id: 'hologram', label: '全息投影' },
];

export function Studio3DApp({ windowId }: AppWindowProps) {
  const studio = useSceneStore((s) => s.studio);
  const lighting = useSceneStore((s) => s.lighting);
  const setStudioModel = useSceneStore((s) => s.setStudioModel);
  const setStudioMaterial = useSceneStore((s) => s.setStudioMaterial);
  const toggleStudioExploded = useSceneStore((s) => s.toggleStudioExploded);
  const setStudioAutoRotate = useSceneStore((s) => s.setStudioAutoRotate);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);
  const isMinimized = useOSStore(
    (s) => s.windows.find((w) => w.id === windowId)?.minimized ?? false,
  );

  const palette = LIGHTING_PRESETS[lighting.preset];
  const meta = STUDIO_MODELS[studio.activeModel];

  return (
    <div className="flex h-full w-full min-h-0 min-w-0 flex-col overflow-hidden sm:flex-row">
      {/* Left: Interactive 3D Viewport — lightweight studio rig with no redundant cubemap FBO */}
      <div className="relative min-h-[220px] min-w-0 flex-1 overflow-hidden bg-[#050811]/70">
        <div className="absolute inset-0">
          <Canvas
            dpr={[1, 1.25]}
            frameloop={isMinimized ? 'never' : 'always'}
            resize={{ scroll: false, debounce: { scroll: 0, resize: 0 } }}
            camera={{ position: [0, 0.85, 5.3], fov: 42 }}
            gl={{
              antialias: true,
              alpha: true,
              stencil: false,
              powerPreference: 'high-performance',
              toneMapping: THREE.ACESFilmicToneMapping,
              toneMappingExposure: 1.15,
            }}
          >
            <Suspense fallback={null}>
              <hemisphereLight args={[palette.primaryLight, '#0A1020', 0.85]} />
              <ambientLight intensity={0.42} />
              <directionalLight position={[5, 6, 5]} intensity={2.6} color={palette.primaryLight} />
              <directionalLight position={[-5, -3, -4]} intensity={2.0} color={palette.rimLight} />
              <pointLight position={[0, 2.5, 4]} intensity={9} color={palette.secondaryLight} />
              <StudioSculpture
                key={`${studio.activeModel}-${studio.materialMode}`}
                modelId={studio.activeModel}
                materialMode={studio.materialMode}
                exploded={studio.exploded}
                autoRotate={studio.autoRotate}
                primaryColor={palette.primaryLight}
                secondaryColor={palette.secondaryLight}
                rimColor={palette.rimLight}
              />
              <OrbitControls enablePan={false} minDistance={2.8} maxDistance={8.5} />
            </Suspense>
          </Canvas>
        </div>

        {/* Top-left floating HUD tag */}
        <div className="pointer-events-none absolute top-3 left-3 z-10 rounded-xl border border-white/10 bg-[#0A1122]/80 px-3 py-2 backdrop-blur-md">
          <div className="flex items-center gap-2">
            <span
              className="h-2 w-2 rounded-full"
              style={{ backgroundColor: meta.accent, boxShadow: `0 0 10px ${meta.accent}` }}
            />
            <span className="font-display text-xs font-semibold text-[#EBF4FF]">
              {meta.name}
            </span>
            <span className="rounded bg-[#5CE1E6]/15 px-1.5 py-0.5 text-[9px] text-[#5CE1E6]">
              桌面同步
            </span>
          </div>
          <p className="mt-0.5 text-[10px] text-[#EBF4FF]/60">
            {meta.subtitle} · {meta.partsCount} 组装配部件 · 拖拽旋转 / 滚轮缩放
          </p>
        </div>

        {/* Bottom quick action bar */}
        <div className="absolute bottom-3 left-3 right-3 z-10 flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={() => {
                toggleStudioExploded();
                triggerPulse(0.7);
              }}
              className={`flex items-center gap-1.5 rounded-lg border px-3 py-1.5 text-[11px] font-medium backdrop-blur-md transition ${
                studio.exploded
                  ? 'border-[#FFB86C]/70 bg-[#FFB86C]/20 text-[#FFB86C]'
                  : 'border-white/15 bg-[#0A1122]/80 text-[#EBF4FF]/80 hover:border-[#5CE1E6]/50'
              }`}
            >
              <Expand className="h-3.5 w-3.5" />
              <span>{studio.exploded ? '还原装配' : '爆炸拆解'}</span>
            </button>

            <button
              type="button"
              onClick={() => setStudioAutoRotate(!studio.autoRotate)}
              className={`flex items-center gap-1.5 rounded-lg border px-3 py-1.5 text-[11px] font-medium backdrop-blur-md transition ${
                studio.autoRotate
                  ? 'border-[#5CE1E6]/60 bg-[#5CE1E6]/15 text-[#5CE1E6]'
                  : 'border-white/15 bg-[#0A1122]/80 text-[#EBF4FF]/70'
              }`}
            >
              <RotateCw className="h-3.5 w-3.5" />
              <span>自转</span>
            </button>
          </div>

          <button
            type="button"
            onClick={() => triggerPulse(1.3)}
            className="flex items-center gap-1.5 rounded-lg border border-[#5CE1E6]/40 bg-[#5CE1E6]/15 px-3 py-1.5 text-[11px] font-medium text-[#5CE1E6] backdrop-blur-md transition hover:bg-[#5CE1E6]/25"
          >
            <Sparkles className="h-3.5 w-3.5" />
            <span>同步桌面脉冲</span>
          </button>
        </div>
      </div>

      {/* Right: Model & Material Inspector Sidebar */}
      <aside className="flex w-full shrink-0 flex-col gap-4 overflow-y-auto border-t border-white/10 bg-[#0A1122]/65 p-4 sm:w-60 sm:border-t-0 sm:border-l">
        <div>
          <div className="mb-2 flex items-center gap-1.5 text-[11px] font-semibold tracking-wider text-[#EBF4FF]/65 uppercase">
            <Layers className="h-3.5 w-3.5 text-[#5CE1E6]" />
            <span>3D 建模雕塑库</span>
          </div>
          <div className="flex flex-col gap-1.5">
            {MODEL_IDS.map((id) => {
              const m = STUDIO_MODELS[id];
              const active = studio.activeModel === id;
              return (
                <button
                  key={id}
                  type="button"
                  onClick={() => {
                    setStudioModel(id);
                    triggerPulse(0.6);
                  }}
                  className={`rounded-xl border p-2.5 text-left transition ${
                    active
                      ? 'border-[#5CE1E6]/60 bg-[#5CE1E6]/12'
                      : 'border-white/10 bg-white/[0.03] hover:border-white/25'
                  }`}
                >
                  <div className="flex items-center justify-between">
                    <span className="font-display text-xs font-semibold text-[#EBF4FF]">
                      {m.subtitle}
                    </span>
                    <span
                      className="h-2 w-2 rounded-full"
                      style={{ backgroundColor: m.accent }}
                    />
                  </div>
                  <p className="mt-0.5 text-[10px] text-[#EBF4FF]/55">{m.name}</p>
                </button>
              );
            })}
          </div>
        </div>

        <div>
          <p className="mb-2 text-[11px] font-semibold tracking-wider text-[#EBF4FF]/65 uppercase">
            物理材质着色模式
          </p>
          <div className="grid grid-cols-2 gap-1.5">
            {MATERIAL_MODES.map((mode) => {
              const active = studio.materialMode === mode.id;
              return (
                <button
                  key={mode.id}
                  type="button"
                  onClick={() => setStudioMaterial(mode.id)}
                  className={`rounded-lg border px-2 py-1.5 text-[11px] font-medium transition ${
                    active
                      ? 'border-[#FFB86C]/70 bg-[#FFB86C]/18 text-[#FFB86C]'
                      : 'border-white/10 bg-white/[0.03] text-[#EBF4FF]/70 hover:border-white/25'
                  }`}
                >
                  {mode.label}
                </button>
              );
            })}
          </div>
        </div>

        <div className="mt-auto rounded-xl border border-white/10 bg-white/[0.03] p-3 text-[11px] leading-relaxed text-[#EBF4FF]/70">
          {meta.description}
        </div>
      </aside>
    </div>
  );
}
