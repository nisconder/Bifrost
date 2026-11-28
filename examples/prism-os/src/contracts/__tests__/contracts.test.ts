import { describe, expect, it } from 'vitest';
import {
  APP_LIST,
  APP_MANIFESTS,
  DEFAULT_SCENE_LIGHTING,
  LIGHTING_PRESETS,
  PRISM_COLORS,
  STUDIO_MODELS,
  getSceneStoreState,
} from '../index';

describe('PRISM OS frozen contracts', () => {
  it('defines all 7 canonical OS applications', () => {
    expect(APP_LIST).toHaveLength(7);
    expect(APP_MANIFESTS.studio3d.pinToDock).toBe(true);
    expect(APP_MANIFESTS.terminal.pinToDock).toBe(true);
  });

  it('defines 4 optical lighting presets and 4 hero 3D models', () => {
    expect(Object.keys(LIGHTING_PRESETS)).toEqual([
      'astral',
      'solar',
      'nebula',
      'obsidian',
    ]);
    expect(Object.keys(STUDIO_MODELS)).toEqual([
      'astrolabe',
      'helios',
      'vessel',
      'reactor',
    ]);
    expect(DEFAULT_SCENE_LIGHTING.preset).toBe('astral');
    expect(PRISM_COLORS.prismCyan).toBe('#5CE1E6');
  });

  it('exposes readable fallback scene store prior to kernel binding', () => {
    const state = getSceneStoreState();
    expect(state.lighting.preset).toBe('astral');
    state.applyPreset('solar');
    expect(getSceneStoreState().lighting.preset).toBe('solar');
    state.applyPreset('astral');
  });
});
