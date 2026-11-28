import { create, type StoreApi, type UseBoundStore } from 'zustand';
import type { OSStoreState } from './os';
import {
  DEFAULT_SCENE_LIGHTING,
  LIGHTING_PRESETS,
  type SceneStoreState,
} from './scene';

const createFallbackOSStore = (): UseBoundStore<StoreApi<OSStoreState>> =>
  create<OSStoreState>((set, get) => ({
    booted: false,
    activeWorkspace: 1,
    missionControlOpen: false,
    spotlightOpen: false,
    windows: [],
    focusedWindowId: null,
    nextZIndex: 10,
    notifications: [],
    vfsNodes: {},
    currentCwd: '/home/prism',

    setBooted: (booted) => set({ booted }),
    setWorkspace: (activeWorkspace) => set({ activeWorkspace }),
    setMissionControl: (missionControlOpen) => set({ missionControlOpen }),
    toggleMissionControl: () =>
      set((s) => ({ missionControlOpen: !s.missionControlOpen })),
    setSpotlight: (spotlightOpen) => set({ spotlightOpen }),
    toggleSpotlight: () => set((s) => ({ spotlightOpen: !s.spotlightOpen })),

    openApp: () => '',
    closeWindow: () => {},
    focusWindow: () => {},
    moveWindow: () => {},
    resizeWindow: () => {},
    toggleMinimize: () => {},
    restoreWindow: () => {},
    toggleMaximize: () => {},
    snapWindow: () => {},

    pushNotification: () => '',
    dismissNotification: (id) =>
      set((s) => ({
        notifications: s.notifications.filter((n) => n.id !== id),
      })),

    setCwd: (currentCwd) => set({ currentCwd }),
    createVFSNode: () => ({ ok: false, error: 'Kernel store not bound' }),
    updateVFSFile: () => ({ ok: false, error: 'Kernel store not bound' }),
    deleteVFSNode: () => ({ ok: false, error: 'Kernel store not bound' }),
    getVFSNode: (path) => get().vfsNodes[path],
    listVFSDirectory: () => [],
    resetDemoDesktop: () => {},
  }));

const createFallbackSceneStore = (): UseBoundStore<StoreApi<SceneStoreState>> =>
  create<SceneStoreState>((set) => ({
    lighting: { ...DEFAULT_SCENE_LIGHTING },
    studio: {
      activeModel: 'astrolabe',
      materialMode: 'crystal',
      exploded: false,
      autoRotate: true,
    },
    audio: {
      playing: false,
      energy: 0,
      bass: 0,
      treble: 0,
    },
    telemetry: {
      fps: 60,
      drawCalls: 0,
      triangles: 0,
      lastPulseAt: 0,
    },
    pulseNonce: 0,
    pulseIntensity: 0,

    applyPreset: (preset) =>
      set((s) => {
        const p = LIGHTING_PRESETS[preset];
        return {
          lighting: {
            ...s.lighting,
            preset,
            bloomIntensity: p.defaultBloom,
            prismDispersion: p.defaultDispersion,
            volumetricDensity: p.defaultVolumetric,
            chromaticAberration: p.defaultChromatic,
          },
        };
      }),
    updateLighting: (patch) =>
      set((s) => ({ lighting: { ...s.lighting, ...patch } })),
    setCameraPreset: (cameraPreset) =>
      set((s) => ({ lighting: { ...s.lighting, cameraPreset } })),
    setQuality: (quality) =>
      set((s) => ({ lighting: { ...s.lighting, quality } })),
    setStudioModel: (activeModel) =>
      set((s) => ({ studio: { ...s.studio, activeModel } })),
    setStudioMaterial: (materialMode) =>
      set((s) => ({ studio: { ...s.studio, materialMode } })),
    setStudioExploded: (exploded) =>
      set((s) => ({ studio: { ...s.studio, exploded } })),
    toggleStudioExploded: () =>
      set((s) => ({ studio: { ...s.studio, exploded: !s.studio.exploded } })),
    setStudioAutoRotate: (autoRotate) =>
      set((s) => ({ studio: { ...s.studio, autoRotate } })),
    setAudioReactive: (patch) =>
      set((s) => ({ audio: { ...s.audio, ...patch } })),
    updateTelemetry: (patch) =>
      set((s) => ({ telemetry: { ...s.telemetry, ...patch } })),
    triggerPulse: (intensity = 1) =>
      set((s) => ({
        pulseNonce: s.pulseNonce + 1,
        pulseIntensity: intensity,
        telemetry: { ...s.telemetry, lastPulseAt: Date.now() },
      })),
    applyPrismFileContent: () => ({ ok: false, error: 'Kernel store not bound' }),
  }));

let boundOSStore: UseBoundStore<StoreApi<OSStoreState>> = createFallbackOSStore();
let boundSceneStore: UseBoundStore<StoreApi<SceneStoreState>> = createFallbackSceneStore();

export function bindKernelStores(
  osStore: UseBoundStore<StoreApi<OSStoreState>>,
  sceneStore: UseBoundStore<StoreApi<SceneStoreState>>,
): void {
  boundOSStore = osStore;
  boundSceneStore = sceneStore;
}

export function useOSStore<T>(selector: (state: OSStoreState) => T): T {
  return boundOSStore(selector);
}

export function useSceneStore<T>(selector: (state: SceneStoreState) => T): T {
  return boundSceneStore(selector);
}

export function getOSStoreState(): OSStoreState {
  return boundOSStore.getState();
}

export function getSceneStoreState(): SceneStoreState {
  return boundSceneStore.getState();
}
