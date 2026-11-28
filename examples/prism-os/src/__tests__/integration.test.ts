import { act, createElement } from 'react';
import ReactDOM, { type Root } from 'react-dom/client';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { APP_MANIFESTS, getOSStoreState, getSceneStoreState, LIGHTING_PRESETS, STUDIO_MODELS,
  type AppId, type StudioModelId, type WindowRect } from '@/contracts';
import { createOSStore, useOSStore, useSceneStore } from '@/store';
import { App } from '@/App';
import { sonicEngine } from '@/apps/sonic/SonicApp';

// The desktop, registry, window shell and stores are real. jsdom has no GPU context for the canvas.
vi.mock('@/scene/PrismCanvas', () => ({ PrismCanvas: () => null }));
vi.mock('@react-three/fiber', async importOriginal => ({
  ...await importOriginal<typeof import('@react-three/fiber')>(),
  Canvas: () => null,
}));

let host: HTMLDivElement, root: Root;
beforeAll(async () => {
  Object.assign(globalThis, { IS_REACT_ACT_ENVIRONMENT: true });
  host = document.createElement('div'); host.id = 'root'; document.body.append(host);
  const create = ReactDOM.createRoot;
  const capture = vi.spyOn(ReactDOM, 'createRoot').mockImplementation((...args) => {
    root = create(...args); return root;
  });
  try { await act(async () => { await import('@/main'); }); }
  finally { capture.mockRestore(); }
});
beforeEach(() => {
  localStorage.clear();
  act(() => {
    useOSStore.setState(useOSStore.getInitialState(), true);
    useSceneStore.setState(useSceneStore.getInitialState(), true);
    root.render(createElement(App));
  });
});
afterEach(() => act(() => root.render(null)));
afterAll(() => { act(() => root.unmount()); host.remove(); });

function find<E extends Element = HTMLElement>(selector: string): E {
  const element = host.querySelector<E>(selector);
  if (!element) throw Error('Desktop element missing: ' + selector);
  return element;
}
function click(element: Element, type = 'click') {
  act(() => { element.dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true })); });
}
function setText(input: HTMLInputElement, text: string) {
  act(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input, text);
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });
}
function shortcut(key: string, init: KeyboardEventInit) {
  act(() => { window.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init })); });
}
function desktop() { act(() => getOSStoreState().setBooted(true)); }
function dock(app: keyof typeof APP_MANIFESTS) {
  click(find('nav[aria-label="PRISM Spatial Dock"] button[aria-label="' + APP_MANIFESTS[app].title + '"]'));
}
function terminal(line: string) {
  const input = find<HTMLInputElement>('input[aria-label="终端命令"]');
  setText(input, line);
  act(() => { input.form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); });
}
function byText(selector: string, text: string) {
  const element = [...host.querySelectorAll(selector)].find(el => el.textContent?.includes(text));
  if (!element) throw Error('Desktop content missing: ' + text);
  return element;
}

describe('integrated PRISM desktop', () => {
  it('binds the production stores at startup and awakens the shell', async () => {
    expect(getOSStoreState()).toBe(useOSStore.getState());
    expect(getSceneStoreState()).toBe(useSceneStore.getState());
    click(byText('button','唤醒空间工作台'));
    await act(async () => { await vi.waitFor(() => expect(getOSStoreState().booted).toBe(true), { timeout: 1800 }); });
    expect(getSceneStoreState().lighting.cameraPreset).toBe('desktop');
    expect(find('nav[aria-label="PRISM Spatial Dock"]').querySelectorAll('button')).toHaveLength(6);
  });

  it('sends terminal commands through the live shell to the scene and lighting controls', () => {
    desktop(); dock('terminal');
    terminal('theme solar'); terminal('bloom 0.8'); terminal('camera orbit');
    expect(getSceneStoreState().lighting).toMatchObject({ preset: 'solar', bloomIntensity: 0.8, cameraPreset: 'orbit' });
    expect(find('header button[title="声光谐振合成器"]').parentElement?.textContent).toContain(LIGHTING_PRESETS.solar.label);
    dock('lighting');
    expect(find<HTMLInputElement>('input[type="range"]').value).toBe('0.8');
    expect(find('[aria-label="命令记录"]').textContent).toContain('camera orbit');
  });

  it('applies the contents of a persisted custom .prism file through the registered explorer', () => {
    desktop(); dock('terminal');
    const payload = JSON.stringify({ preset: 'nebula', bloomIntensity: 0.4, studioModel: 'vessel' });
    terminal("write ~/presets/bench.prism '" + payload + "'");
    expect(createOSStore(localStorage).getState().getVFSNode('presets/bench.prism')?.content).toBe(payload);
    dock('files'); click(find('button[aria-label="presets"]'),'dblclick'); click(find('button[aria-label="bench.prism"]'));
    expect(find('aside[aria-label="文件预览"]').textContent).toContain(payload);
    expect(getSceneStoreState().lighting.preset).toBe('astral');
    click(find('button[aria-label="bench.prism"]'),'dblclick');
    expect(getSceneStoreState().lighting).toMatchObject({ preset: 'nebula', bloomIntensity: 0.4 });
    expect(getSceneStoreState().studio.activeModel).toBe('vessel');
    expect(getOSStoreState().notifications.at(-1)).toMatchObject({ body: 'bench.prism', tone: 'prism' });
  });

  it('restores a minimized snapped window in its original workspace from Mission Control', () => {
    desktop(); dock('terminal');
    const id = getOSStoreState().focusedWindowId!;
    click(find('button[title="左半屏贴靠"]'));
    const snapped = getOSStoreState().windows.find(w => w.id === id)!;
    expect(snapped.snapZone).toBe('left');
    click(find('button[title="最小化"]'));
    shortcut('2', { altKey: true }); shortcut('m', { altKey: true });
    expect(getOSStoreState()).toMatchObject({ activeWorkspace: 2, missionControlOpen: true });
    const card = [...host.querySelectorAll('button')].find(el => el.textContent?.includes(APP_MANIFESTS.terminal.title) && el.textContent.includes('已最小化'));
    expect(card).toBeDefined(); click(card!);
    expect(getOSStoreState()).toMatchObject({ activeWorkspace: 1, focusedWindowId: id, missionControlOpen: false });
    expect(getOSStoreState().windows.find(w => w.id === id)).toMatchObject({ minimized: false, rect: snapped.rect, snapZone: 'left' });
    expect(find('input[aria-label="终端命令"]')).toBeInstanceOf(HTMLInputElement);
  });

  it('routes one global Spotlight shortcut to the matched file in the registered application', () => {
    desktop(); shortcut('k', { ctrlKey: true });
    const input = find<HTMLInputElement>('[role="combobox"]'); setText(input,'caustics.glsl');
    act(() => { input.dispatchEvent(new KeyboardEvent('keydown',{ key: 'Enter', bubbles: true, cancelable: true })); });
    expect(getOSStoreState().spotlightOpen).toBe(false);
    expect(find('aside[aria-label="文件预览"]').textContent).toContain('float caustic');
  });
});

const presetModels = [
  ['solar', 'helios'], ['nebula', 'vessel'], ['obsidian', 'reactor'], ['astral', 'astrolabe'],
] as const;

function appFrames(app: AppId) {
  return [...host.querySelectorAll<HTMLElement>('.prism-specular-rim')].filter(frame =>
    frame.querySelector('span.font-display')?.textContent === APP_MANIFESTS[app].title);
}

function studioModelIs(id: StudioModelId) {
  expect(getSceneStoreState().studio.activeModel).toBe(id);
  // Every model name appears in the library. Only the selected model has its inspection description displayed.
  expect(appFrames('studio3d')[0].querySelector('aside')?.textContent).toContain(STUDIO_MODELS[id].description);
}

function expectDrawnRect(frame: HTMLElement, rect: WindowRect) {
  expect([frame.style.left, frame.style.top, frame.style.width, frame.style.height])
    .toEqual([rect.x, rect.y, rect.width, rect.height].map(n => n + 'px'));
}

describe('model selection across desktop apps', () => {
  it('changes all four models from the studio inspector while preserving material and exploded view', () => {
    desktop(); dock('studio3d');
    click(byText('button', '精密线框')); click(byText('button', '爆炸拆解'));
    for (const [, model] of presetModels) {
      click(byText('aside button', STUDIO_MODELS[model].name));
      studioModelIs(model);
      expect(getSceneStoreState().studio).toMatchObject({ materialMode: 'wireframe', exploded: true });
    }
  });

  it('applies all four shipped files to the lighting and the open studio inspector', () => {
    desktop(); dock('studio3d'); dock('files');
    click(find('button[aria-label="presets"]'), 'dblclick');
    for (const [preset, model] of presetModels) {
      click(find('button[aria-label="' + preset + '.prism"]'), 'dblclick');
      studioModelIs(model);
      expect(getSceneStoreState().lighting.preset).toBe(preset);
      expect(getOSStoreState().notifications.at(-1)).toMatchObject({ tone: 'prism', body: preset + '.prism' });
    }
  });

  it('updates the open inspector from each terminal model command without changing lighting', () => {
    desktop(); dock('studio3d'); dock('terminal');
    const lighting = getSceneStoreState().lighting;
    for (const [, model] of presetModels) {
      terminal('model ' + model);
      studioModelIs(model);
      expect(getSceneStoreState().lighting).toBe(lighting);
    }
    terminal('model unknown');
    studioModelIs('astrolabe');
    expect(find('[aria-label="命令记录"]').textContent).toContain('Usage: model');
  });
});

describe('window restoration in the mounted shell', () => {
  it.each(['studio3d', 'terminal'] as const)('restores exact %s CSS bounds from floating and split layouts', app => {
    desktop(); dock(app);
    const frame = appFrames(app)[0], id = getOSStoreState().focusedWindowId!;
    const state = () => getOSStoreState().windows.find(w => w.id === id)!;
    const control = (title: string) => frame.querySelector<HTMLButtonElement>('button[title="' + title + '"]')!;
    const original = { x: 96.5, y: 78, width: 622.5, height: 404 };
    act(() => getOSStoreState().resizeWindow(id, original));
    expectDrawnRect(frame, original);
    const studio = getSceneStoreState().studio;
    for (let i = 0; i < 2; i++) {
      click(control('最大化'));
      expect(state().maximized).toBe(true);
      expect(state().rect.width).toBeGreaterThan(original.width);
      expectDrawnRect(frame, state().rect);
      // The browser also bubbles a dblclick from titlebar buttons.
      click(control('还原'), 'dblclick');
      expect(state().maximized).toBe(true);
      click(control('还原'));
      expect(state()).toMatchObject({ maximized: false, snapZone: 'none', rect: original });
      expectDrawnRect(frame, original);
    }
    click(control('左半屏贴靠'));
    const split = state().rect;
    const titleBar = control('最大化').parentElement!.parentElement!;
    click(titleBar, 'dblclick'); expect(state().maximized).toBe(true);
    click(titleBar, 'dblclick');
    expect(state()).toMatchObject({ maximized: false, snapZone: 'left', rect: split, restoreRect: original });
    expectDrawnRect(frame, split);
    expect(getOSStoreState().focusedWindowId).toBe(id);
    expect(getOSStoreState().windows).toHaveLength(1);
    expect(getSceneStoreState().studio).toBe(studio);
  });
});

describe('shared Sonic playback', () => {
  it('focuses and restores the same speaker window across repeated clicks and workspace changes', () => {
    const canvas = vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
    try {
      desktop();
      const speaker = find('header button[title="声光谐振合成器"]');
      click(speaker); click(speaker);
      const sonicId = getOSStoreState().focusedWindowId!;
      expect(appFrames('sonic')).toHaveLength(1);
      dock('terminal'); click(speaker);
      expect(getOSStoreState().focusedWindowId).toBe(sonicId);
      click(appFrames('sonic')[0].querySelector('button[title="最小化"]')!);
      shortcut('2', { altKey: true }); click(speaker);
      const sonicWindows = getOSStoreState().windows.filter(w => w.appId === 'sonic');
      expect(sonicWindows).toHaveLength(1);
      expect(sonicWindows[0]).toMatchObject({ id: sonicId, minimized: false, workspace: 1 });
      expect(getOSStoreState()).toMatchObject({ focusedWindowId: sonicId, activeWorkspace: 1 });
    } finally { canvas.mockRestore(); }
  });

  it('uses one Web Audio context and FFT feed and synchronizes tempo, play and stop across two views', () => {
    const canvas = vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
    const readBins = vi.fn((values: Uint8Array) => values.fill(128));
    const analyser = vi.fn(() => ({ connect: vi.fn(), getByteFrequencyData: readBins }));
    const close = vi.fn(async () => {});
    const audioContext = vi.fn(function () {
      const parameter = () => ({ value: 0, setValueAtTime: vi.fn(), exponentialRampToValueAtTime: vi.fn() });
      return { currentTime: 0, destination: {}, close, createAnalyser: analyser,
        createGain: () => ({ connect: vi.fn(), gain: parameter() }),
        createBiquadFilter: () => ({ connect: vi.fn(), frequency: parameter(), Q: parameter() }),
        createOscillator: () => ({ connect: vi.fn(), disconnect: vi.fn(), start: vi.fn(), stop: vi.fn(), frequency: parameter() }) };
    });
    vi.stubGlobal('AudioContext', audioContext);
    vi.useFakeTimers({ toFake: ['requestAnimationFrame', 'cancelAnimationFrame', 'setInterval', 'clearInterval'] });
    const initialTempo = sonicEngine.getSnapshot().tempo;
    try {
      desktop(); click(find('header button[title="声光谐振合成器"]'));
      dock('terminal'); terminal('launch sonic');
      const views = appFrames('sonic');
      expect(views).toHaveLength(2);
      const sliders = views.map(frame => frame.querySelector<HTMLInputElement>('input[type="range"]')!);
      setText(sliders[0], '112');
      expect(sliders.map(s => s.value)).toEqual(['112', '112']);
      const playback = (frame: HTMLElement, label: string) => [...frame.querySelectorAll('button')].find(b => b.textContent === label)!;
      click(playback(views[0], '启动声光谐振'));
      expect(views.every(frame => !!playback(frame, '停止谐振'))).toBe(true);
      setText(sliders[1], '120'); expect(sliders[0].value).toBe('120');
      expect(audioContext).toHaveBeenCalledTimes(1); expect(analyser).toHaveBeenCalledTimes(1);
      act(() => { vi.advanceTimersByTime(17); });
      expect(readBins).toHaveBeenCalledTimes(1);
      expect(getSceneStoreState().audio.playing).toBe(true);
      expect(getSceneStoreState().audio.energy).toBeGreaterThan(0);
      click(playback(views[1], '停止谐振'));
      expect(views.every(frame => !!playback(frame, '启动声光谐振'))).toBe(true);
      expect(getSceneStoreState().audio).toEqual({ playing: false, energy: 0, bass: 0, treble: 0 });
      act(() => { vi.advanceTimersByTime(34); });
      expect(readBins).toHaveBeenCalledTimes(1); expect(close).toHaveBeenCalledTimes(1);
    } finally {
      act(() => { if (sonicEngine.getSnapshot().playing) sonicEngine.stop(); sonicEngine.setTempo(initialTempo); });
      vi.useRealTimers(); vi.unstubAllGlobals(); canvas.mockRestore();
    }
  });
});
