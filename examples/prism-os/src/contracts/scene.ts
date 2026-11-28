export type LightingPresetId = 'astral' | 'solar' | 'nebula' | 'obsidian';
export type CameraPresetId = 'boot' | 'desktop' | 'mission' | 'studio' | 'orbit';
export type QualityLevel = 'ultra' | 'balanced' | 'eco';
export type StudioModelId = 'astrolabe' | 'helios' | 'vessel' | 'reactor';
export type StudioMaterialMode = 'crystal' | 'titanium' | 'wireframe' | 'hologram';

export interface LightingPresetPalette {
  id: LightingPresetId;
  label: string;
  subtitle: string;
  bg: string;
  fog: string;
  primaryLight: string;
  secondaryLight: string;
  rimLight: string;
  beamColor: string;
  causticColor: string;
  particleColor: string;
  defaultBloom: number;
  defaultDispersion: number;
  defaultVolumetric: number;
  defaultChromatic: number;
}

export interface StudioModelMeta {
  id: StudioModelId;
  name: string;
  subtitle: string;
  description: string;
  partsCount: number;
  accent: string;
}

export interface SceneLightingConfig {
  preset: LightingPresetId;
  bloomIntensity: number;
  chromaticAberration: number;
  volumetricDensity: number;
  prismDispersion: number;
  rotationSpeed: number;
  quality: QualityLevel;
  cameraPreset: CameraPresetId;
  pointerLightEnabled: boolean;
}

export interface StudioInspectionState {
  activeModel: StudioModelId;
  materialMode: StudioMaterialMode;
  exploded: boolean;
  autoRotate: boolean;
}

export interface AudioReactiveState {
  playing: boolean;
  energy: number;
  bass: number;
  treble: number;
}

export interface SceneTelemetry {
  fps: number;
  drawCalls: number;
  triangles: number;
  lastPulseAt: number;
}

export interface PrismPresetFilePayload {
  preset?: LightingPresetId;
  bloomIntensity?: number;
  chromaticAberration?: number;
  volumetricDensity?: number;
  prismDispersion?: number;
  rotationSpeed?: number;
  cameraPreset?: CameraPresetId;
  studioModel?: StudioModelId;
}

export interface SceneStoreState {
  lighting: SceneLightingConfig;
  studio: StudioInspectionState;
  audio: AudioReactiveState;
  telemetry: SceneTelemetry;
  pulseNonce: number;
  pulseIntensity: number;

  applyPreset: (preset: LightingPresetId) => void;
  updateLighting: (patch: Partial<SceneLightingConfig>) => void;
  setCameraPreset: (cameraPreset: CameraPresetId) => void;
  setQuality: (quality: QualityLevel) => void;
  setStudioModel: (model: StudioModelId) => void;
  setStudioMaterial: (mode: StudioMaterialMode) => void;
  setStudioExploded: (exploded: boolean) => void;
  toggleStudioExploded: () => void;
  setStudioAutoRotate: (autoRotate: boolean) => void;
  setAudioReactive: (patch: Partial<AudioReactiveState>) => void;
  updateTelemetry: (patch: Partial<SceneTelemetry>) => void;
  triggerPulse: (intensity?: number) => void;
  applyPrismFileContent: (
    jsonText: string,
  ) => { ok: boolean; appliedPreset?: LightingPresetId; error?: string };
}

export const LIGHTING_PRESETS: Record<LightingPresetId, LightingPresetPalette> = {
  astral: {
    id: 'astral',
    label: '星曜棱镜',
    subtitle: 'Astral Prism — 深空青紫折射光',
    bg: '#060913',
    fog: '#091022',
    primaryLight: '#5CE1E6',
    secondaryLight: '#A78BFA',
    rimLight: '#FFB86C',
    beamColor: '#67E8F9',
    causticColor: '#5CE1E6',
    particleColor: '#BAE6FD',
    defaultBloom: 1.15,
    defaultDispersion: 0.72,
    defaultVolumetric: 0.95,
    defaultChromatic: 0.0018,
  },
  solar: {
    id: 'solar',
    label: '日冕焦散',
    subtitle: 'Solar Caustic — 暖琥珀钨丝光学台',
    bg: '#0C0807',
    fog: '#1A110C',
    primaryLight: '#FFB86C',
    secondaryLight: '#F97316',
    rimLight: '#5CE1E6',
    beamColor: '#FDBA74',
    causticColor: '#F59E0B',
    particleColor: '#FEF3C7',
    defaultBloom: 1.35,
    defaultDispersion: 0.85,
    defaultVolumetric: 1.15,
    defaultChromatic: 0.0022,
  },
  nebula: {
    id: 'nebula',
    label: '双色星云',
    subtitle: 'Dichroic Nebula — 高饱和品红与极光青',
    bg: '#080614',
    fog: '#150C2E',
    primaryLight: '#C084FC',
    secondaryLight: '#38BDF8',
    rimLight: '#F472B6',
    beamColor: '#E879F9',
    causticColor: '#818CF8',
    particleColor: '#F5D0FE',
    defaultBloom: 1.45,
    defaultDispersion: 0.92,
    defaultVolumetric: 1.2,
    defaultChromatic: 0.003,
  },
  obsidian: {
    id: 'obsidian',
    label: '黑曜精密',
    subtitle: 'Obsidian Precision — 冷冽单色光学仪器',
    bg: '#05070C',
    fog: '#0B101B',
    primaryLight: '#EBF4FF',
    secondaryLight: '#64748B',
    rimLight: '#5CE1E6',
    beamColor: '#CBD5E1',
    causticColor: '#94A3B8',
    particleColor: '#E2E8F0',
    defaultBloom: 0.85,
    defaultDispersion: 0.48,
    defaultVolumetric: 0.7,
    defaultChromatic: 0.001,
  },
};

export const STUDIO_MODELS: Record<StudioModelId, StudioModelMeta> = {
  astrolabe: {
    id: 'astrolabe',
    name: 'Chronos Astrolabe',
    subtitle: '时序浑天仪',
    description: '三轴嵌套黄铜与蓝宝石星盘环轨，中央悬浮高折射率双色晶体核心。',
    partsCount: 18,
    accent: '#5CE1E6',
  },
  helios: {
    id: 'helios',
    name: 'Helios Optical Engine',
    subtitle: '赫利俄斯光学引擎',
    description: '多叶片机械光圈快门、同轴光学透镜组与高能焦散聚能芯。',
    partsCount: 22,
    accent: '#FFB86C',
  },
  vessel: {
    id: 'vessel',
    name: 'Origami Crystal Vessel',
    subtitle: '折纸晶体容器',
    description: '多面体折射水晶外廓与内部悬浮光纤微束，展现极致物理透射与色散。',
    partsCount: 14,
    accent: '#A78BFA',
  },
  reactor: {
    id: 'reactor',
    name: 'Quantum Torus Reactor',
    subtitle: '量子环面反应堆',
    description: '双螺旋阳极钛金磁约束线圈、悬浮磁环与脉动等离子能量腔。',
    partsCount: 24,
    accent: '#34D399',
  },
};

export const DEFAULT_SCENE_LIGHTING: SceneLightingConfig = {
  preset: 'astral',
  bloomIntensity: LIGHTING_PRESETS.astral.defaultBloom,
  chromaticAberration: LIGHTING_PRESETS.astral.defaultChromatic,
  volumetricDensity: LIGHTING_PRESETS.astral.defaultVolumetric,
  prismDispersion: LIGHTING_PRESETS.astral.defaultDispersion,
  rotationSpeed: 1.0,
  quality: 'ultra',
  cameraPreset: 'boot',
  pointerLightEnabled: true,
};
