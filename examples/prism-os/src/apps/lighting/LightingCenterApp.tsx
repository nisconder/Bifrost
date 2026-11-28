import { Sparkles, Camera, Zap, Sliders, Gauge } from 'lucide-react';
import {
  LIGHTING_PRESETS,
  type AppWindowProps,
  type CameraPresetId,
  type LightingPresetId,
  type QualityLevel,
  useSceneStore,
} from '@/contracts';

const PRESET_IDS: LightingPresetId[] = ['astral', 'solar', 'nebula', 'obsidian'];
const CAMERA_OPTIONS: { id: CameraPresetId; label: string }[] = [
  { id: 'desktop', label: '标准工作台' },
  { id: 'orbit', label: '轨道环视' },
  { id: 'studio', label: '棱镜特写' },
  { id: 'mission', label: '广角总览' },
];
const QUALITY_OPTIONS: { id: QualityLevel; label: string }[] = [
  { id: 'ultra', label: 'Ultra' },
  { id: 'balanced', label: 'Balanced' },
  { id: 'eco', label: 'Eco' },
];

export function LightingCenterApp(_props: AppWindowProps) {
  const lighting = useSceneStore((s) => s.lighting);
  const applyPreset = useSceneStore((s) => s.applyPreset);
  const updateLighting = useSceneStore((s) => s.updateLighting);
  const setCameraPreset = useSceneStore((s) => s.setCameraPreset);
  const setQuality = useSceneStore((s) => s.setQuality);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);

  return (
    <div className="flex h-full flex-col gap-5 overflow-y-auto p-4 text-[#EBF4FF]">
      {/* Lighting Presets */}
      <section>
        <div className="mb-2.5 flex items-center justify-between">
          <div className="flex items-center gap-1.5 text-xs font-semibold tracking-wider text-[#EBF4FF]/80">
            <Sparkles className="h-3.5 w-3.5 text-[#5CE1E6]" />
            <span>光学主题预设</span>
          </div>
          <button
            type="button"
            onClick={() => triggerPulse(1.5)}
            className="flex items-center gap-1 rounded-lg border border-[#5CE1E6]/45 bg-[#5CE1E6]/15 px-2.5 py-1 text-[11px] font-medium text-[#5CE1E6] transition hover:bg-[#5CE1E6]/25"
          >
            <Zap className="h-3 w-3" />
            <span>释放光波脉冲</span>
          </button>
        </div>

        <div className="grid grid-cols-2 gap-2">
          {PRESET_IDS.map((id) => {
            const p = LIGHTING_PRESETS[id];
            const active = lighting.preset === id;
            return (
              <button
                key={id}
                type="button"
                onClick={() => {
                  applyPreset(id);
                  triggerPulse(1.0);
                }}
                className={`rounded-xl border p-3 text-left transition ${
                  active
                    ? 'border-[#5CE1E6]/75 bg-white/10 shadow-[0_0_24px_-8px_rgba(92,225,230,0.55)]'
                    : 'border-white/10 bg-white/[0.03] hover:border-white/25'
                }`}
              >
                <div className="flex items-center justify-between">
                  <span className="font-display text-xs font-semibold">{p.label}</span>
                  <div className="flex items-center gap-1">
                    <span
                      className="h-2.5 w-2.5 rounded-full"
                      style={{ backgroundColor: p.primaryLight }}
                    />
                    <span
                      className="h-2.5 w-2.5 rounded-full"
                      style={{ backgroundColor: p.rimLight }}
                    />
                  </div>
                </div>
                <p className="mt-1 truncate text-[10px] text-[#EBF4FF]/55">{p.subtitle}</p>
              </button>
            );
          })}
        </div>
      </section>

      {/* Real-time Shader & PostFX Sliders */}
      <section className="space-y-3 rounded-xl border border-white/10 bg-white/[0.03] p-3.5">
        <div className="flex items-center gap-1.5 text-xs font-semibold tracking-wider text-[#EBF4FF]/80">
          <Sliders className="h-3.5 w-3.5 text-[#FFB86C]" />
          <span>着色器与后处理参数</span>
        </div>

        <SliderRow
          label="HDR 泛光强度 (Bloom)"
          value={lighting.bloomIntensity}
          min={0}
          max={2.2}
          step={0.05}
          display={lighting.bloomIntensity.toFixed(2)}
          onChange={(v) => updateLighting({ bloomIntensity: v })}
        />

        <SliderRow
          label="体积光束密度 (God-Rays)"
          value={lighting.volumetricDensity}
          min={0}
          max={1.5}
          step={0.05}
          display={lighting.volumetricDensity.toFixed(2)}
          onChange={(v) => updateLighting({ volumetricDensity: v })}
        />

        <SliderRow
          label="棱镜折射色散 (Dispersion)"
          value={lighting.prismDispersion}
          min={0}
          max={1.0}
          step={0.02}
          display={`${Math.round(lighting.prismDispersion * 100)}%`}
          onChange={(v) => updateLighting({ prismDispersion: v })}
        />

        <SliderRow
          label="镜头色差 (Chromatic)"
          value={lighting.chromaticAberration}
          min={0}
          max={0.008}
          step={0.0002}
          display={(lighting.chromaticAberration * 1000).toFixed(1)}
          onChange={(v) => updateLighting({ chromaticAberration: v })}
        />

        <SliderRow
          label="星盘旋转速度 (Torque)"
          value={lighting.rotationSpeed}
          min={0}
          max={2.5}
          step={0.1}
          display={`${lighting.rotationSpeed.toFixed(1)}x`}
          onChange={(v) => updateLighting({ rotationSpeed: v })}
        />

        <label className="flex cursor-pointer items-center justify-between pt-1 text-xs">
          <span className="text-[#EBF4FF]/75">指针追踪实时光源</span>
          <input
            type="checkbox"
            checked={lighting.pointerLightEnabled}
            onChange={(e) => updateLighting({ pointerLightEnabled: e.target.checked })}
            className="h-4 w-4 accent-[#5CE1E6]"
          />
        </label>
      </section>

      {/* Camera Choreography */}
      <section>
        <div className="mb-2 flex items-center gap-1.5 text-xs font-semibold tracking-wider text-[#EBF4FF]/80">
          <Camera className="h-3.5 w-3.5 text-[#A78BFA]" />
          <span>3D 空间机位运镜</span>
        </div>
        <div className="grid grid-cols-2 gap-1.5">
          {CAMERA_OPTIONS.map((cam) => {
            const active = lighting.cameraPreset === cam.id;
            return (
              <button
                key={cam.id}
                type="button"
                onClick={() => setCameraPreset(cam.id)}
                className={`rounded-lg border px-3 py-1.5 text-xs font-medium transition ${
                  active
                    ? 'border-[#A78BFA]/70 bg-[#A78BFA]/20 text-[#EBF4FF]'
                    : 'border-white/10 bg-white/[0.03] text-[#EBF4FF]/70 hover:border-white/25'
                }`}
              >
                {cam.label}
              </button>
            );
          })}
        </div>
      </section>

      {/* Render Quality Tier */}
      <section>
        <div className="mb-2 flex items-center gap-1.5 text-xs font-semibold tracking-wider text-[#EBF4FF]/80">
          <Gauge className="h-3.5 w-3.5 text-[#34D399]" />
          <span>渲染画质档位</span>
        </div>
        <div className="grid grid-cols-3 gap-1.5">
          {QUALITY_OPTIONS.map((q) => {
            const active = lighting.quality === q.id;
            return (
              <button
                key={q.id}
                type="button"
                onClick={() => setQuality(q.id)}
                className={`rounded-lg border px-2.5 py-1.5 text-xs font-medium transition ${
                  active
                    ? 'border-[#34D399]/70 bg-[#34D399]/20 text-[#34D399]'
                    : 'border-white/10 bg-white/[0.03] text-[#EBF4FF]/65 hover:border-white/25'
                }`}
              >
                {q.label}
              </button>
            );
          })}
        </div>
      </section>
    </div>
  );
}

function SliderRow({
  label,
  value,
  min,
  max,
  step,
  display,
  onChange,
}: {
  label: string;
  value: number;
  min: number;
  max: number;
  step: number;
  display: string;
  onChange: (v: number) => void;
}) {
  return (
    <div className="space-y-1">
      <div className="flex items-center justify-between text-[11px]">
        <span className="text-[#EBF4FF]/75">{label}</span>
        <span className="font-mono-tabular text-[#5CE1E6]">{display}</span>
      </div>
      <input
        type="range"
        min={min}
        max={max}
        step={step}
        value={value}
        onChange={(e) => onChange(parseFloat(e.target.value))}
        className="prism-slider w-full"
      />
    </div>
  );
}
