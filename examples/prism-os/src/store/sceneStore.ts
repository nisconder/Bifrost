import { create } from 'zustand';
import { DEFAULT_SCENE_LIGHTING, LIGHTING_PRESETS, STUDIO_MODELS, type CameraPresetId,
  type LightingPresetId, type PrismPresetFilePayload, type SceneLightingConfig, type SceneStoreState } from '@/contracts';

export const CAMERA_PRESETS: readonly CameraPresetId[] = ['boot', 'desktop', 'mission', 'studio', 'orbit'];
export const LIGHTING_LIMITS = { bloomIntensity: 2.2, chromaticAberration: 0.008, volumetricDensity: 1.5,
  prismDispersion: 1, rotationSpeed: 2.5 } as const;
const numericFields = Object.keys(LIGHTING_LIMITS) as (keyof typeof LIGHTING_LIMITS)[];

function withPreset(lighting: SceneLightingConfig, id: LightingPresetId): SceneLightingConfig {
  const p = LIGHTING_PRESETS[id];
  return { ...lighting, preset: id, bloomIntensity: p.defaultBloom, prismDispersion: p.defaultDispersion,
    volumetricDensity: p.defaultVolumetric, chromaticAberration: p.defaultChromatic };
}

function parsePreset(text: string): PrismPresetFilePayload {
  const value = JSON.parse(text);
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw Error('Expected a preset object');
  const keys = Object.keys(value);
  const supported = ['preset', 'cameraPreset', 'studioModel', ...numericFields];
  if (!keys.length || keys.some(key => !supported.includes(key))) throw Error('Unrecognized or empty preset');
  if ('preset' in value && (typeof value.preset !== 'string' || !Object.hasOwn(LIGHTING_PRESETS, value.preset))) throw Error('Unknown lighting preset');
  if ('cameraPreset' in value && !CAMERA_PRESETS.includes(value.cameraPreset)) throw Error('Unknown camera preset');
  if ('studioModel' in value && (typeof value.studioModel !== 'string' || !Object.hasOwn(STUDIO_MODELS, value.studioModel))) throw Error('Unknown studio model');
  for (const key of numericFields) {
    if (key in value && (!Number.isFinite(value[key]) || value[key] < 0 || value[key] > LIGHTING_LIMITS[key])) {
      throw Error(key + ' must be between 0 and ' + LIGHTING_LIMITS[key]);
    }
  }
  return value;
}

export function createSceneStore() {
  return create<SceneStoreState>(set => ({
    lighting: { ...DEFAULT_SCENE_LIGHTING },
    studio: { activeModel: 'astrolabe', materialMode: 'crystal', exploded: false, autoRotate: true },
    audio: { playing: false, energy: 0, bass: 0, treble: 0 },
    telemetry: { fps: 0, drawCalls: 0, triangles: 0, lastPulseAt: 0 }, pulseNonce: 0, pulseIntensity: 0,
    applyPreset: id => set(s => ({ lighting: withPreset(s.lighting, id) })),
    updateLighting: patch => set(s => {
      const lighting = { ...(patch.preset ? withPreset(s.lighting, patch.preset) : s.lighting), ...patch };
      for (const key of numericFields) {
        const value = lighting[key];
        lighting[key] = Number.isFinite(value) ? Math.max(0, Math.min(LIGHTING_LIMITS[key], value)) : s.lighting[key];
      }
      return { lighting };
    }),
    setCameraPreset: cameraPreset => set(s => ({ lighting: { ...s.lighting, cameraPreset } })),
    setQuality: quality => set(s => ({ lighting: { ...s.lighting, quality } })),
    setStudioModel: activeModel => set(s => ({ studio: { ...s.studio, activeModel } })),
    setStudioMaterial: materialMode => set(s => ({ studio: { ...s.studio, materialMode } })),
    setStudioExploded: exploded => set(s => ({ studio: { ...s.studio, exploded } })),
    toggleStudioExploded: () => set(s => ({ studio: { ...s.studio, exploded: !s.studio.exploded } })),
    setStudioAutoRotate: autoRotate => set(s => ({ studio: { ...s.studio, autoRotate } })),
    setAudioReactive: patch => set(s => ({ audio: { ...s.audio, ...patch } })),
    updateTelemetry: patch => set(s => ({ telemetry: { ...s.telemetry, ...patch } })),
    triggerPulse: (intensity = 1) => set(s => ({ pulseNonce: s.pulseNonce + 1,
      pulseIntensity: Number.isFinite(intensity) ? Math.max(0, intensity) : 1,
      telemetry: { ...s.telemetry, lastPulseAt: Date.now() } })),
    applyPrismFileContent: text => {
      try {
        const { preset, studioModel, ...overrides } = parsePreset(text);
        set(s => ({ lighting: { ...(preset ? withPreset(s.lighting, preset) : s.lighting), ...overrides },
          studio: studioModel ? { ...s.studio, activeModel: studioModel } : s.studio }));
        return { ok: true, appliedPreset: preset };
      } catch (error) { return { ok: false, error: error instanceof Error ? error.message : 'Invalid preset JSON' }; }
    },
  }));
}

export const useSceneStore = createSceneStore();
