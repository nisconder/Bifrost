import { beforeEach, describe, expect, it, vi } from 'vitest';
import { APP_MANIFESTS, LIGHTING_PRESETS } from '@/contracts';
import { createOSStore, createSceneStore, useOSStore } from '@/store';
import { clampWindow, completeCommand, createSeedVFS, desktopBounds, executeCommand, HOME_PATH, initialRect, snapRect, VFS_STORAGE_KEY } from '@/kernel';

const vp = { width: 1281, height: 800 };
beforeEach(() => localStorage.clear());

describe('window manager', () => {
  it('keeps floating and split windows inside the safe area even below minimum size', () => {
    for (const size of [vp, { width: 280, height: 250 }, { width: 1, height: 1 }]) {
      const area = desktopBounds(size);
      const rect = clampWindow({ x: -300, y: 900, width: 1800, height: 5 }, APP_MANIFESTS.terminal.minSize, size);
      for (const r of [rect, snapRect('left', size), snapRect('right', size), snapRect('maximize', size)]) {
        expect(r.width).toBeGreaterThan(0); expect(r.height).toBeGreaterThan(0);
        expect(r.x).toBeGreaterThanOrEqual(area.x); expect(r.y).toBeGreaterThanOrEqual(area.y);
        expect(r.x + r.width).toBeLessThanOrEqual(area.x + area.width);
        expect(r.y + r.height).toBeLessThanOrEqual(area.y + area.height);
      }
    }
    const left = snapRect('left', vp), right = snapRect('right', vp);
    expect(left.x + left.width).toBeLessThan(right.x);
    expect(Math.abs(left.width - right.width)).toBeLessThanOrEqual(1);
  });

  it('preserves the floating rectangle through snap transitions and restores it on drag', () => {
    const store = createOSStore(null), os = store.getState();
    const id = os.openApp('files', { viewport: vp });
    const win = () => store.getState().windows[0], initial = win().rect;
    os.snapWindow(id, 'right', vp); os.toggleMaximize(id, vp);
    expect(win().rect).toEqual(desktopBounds(vp));
    os.toggleMaximize(id, vp);
    expect(win()).toMatchObject({ snapZone: 'right', rect: snapRect('right', vp), restoreRect: initial });
    os.snapWindow(id, 'none', vp); expect(win().rect).toEqual(initial);
    os.snapWindow(id, 'left', vp); os.moveWindow(id, 80, 75, vp);
    expect(win()).toMatchObject({ snapZone: 'none', maximized: false, rect: { ...initial, x: 80, y: 75 } });
    os.resizeWindow(id, { x: 80, y: 75, width: 4, height: 5 }, vp);
    expect(win().rect).toMatchObject(APP_MANIFESTS.files.minSize);
  });

  it('round-trips exact custom dimensions and coordinates across repeated maximize requests', () => {
    const store = createOSStore(null), os = store.getState();
    const id = os.openApp('studio3d', { viewport: vp });
    const original = { x: 113.5, y: 82.25, width: 702.5, height: 401.75 };
    os.resizeWindow(id, original, vp);
    for (let i = 0; i < 3; i++) {
      os.toggleMaximize(id, vp);
      os.snapWindow(id, 'maximize', vp);
      expect(store.getState().windows[0]).toMatchObject({ maximized: true, rect: desktopBounds(vp), restoreRect: original });
      os.toggleMaximize(id, vp);
      expect(store.getState().windows[0]).toMatchObject({ maximized: false, snapZone: 'none', rect: original, restoreRect: undefined });
    }
  });

  it.each(['left', 'right'] as const)('restores the %s split and retains the original floating drag size', zone => {
    const store = createOSStore(null), os = store.getState();
    const id = os.openApp('studio3d', { viewport: vp });
    const original = { x: 72, y: 91, width: 731, height: 425 };
    const win = () => store.getState().windows[0];
    os.resizeWindow(id, original, vp);
    os.snapWindow(id, zone, vp);
    const split = win().rect;
    os.toggleMaximize(id, vp); os.snapWindow(id, 'maximize', vp);
    os.toggleMaximize(id, vp);
    expect(win()).toMatchObject({ maximized: false, snapZone: zone, rect: split, restoreRect: original });
    os.toggleMaximize(id, vp);
    os.moveWindow(id, 150, 82, vp);
    expect(win()).toMatchObject({ maximized: false, snapZone: 'none', rect: { ...original, x: 150, y: 82 } });
    os.toggleMaximize(id, vp); os.toggleMaximize(id, vp);
    expect(win().snapZone).toBe('none');
  });

  it('preserves the saved rectangle during viewport reflow and clamps it on restore', () => {
    const os = useOSStore.getState();
    const original = { x: 125, y: 81, width: 740, height: 440 };
    const small = { width: 540, height: 420 };
    const changeViewport = (size: typeof vp) => {
      vi.stubGlobal('innerWidth', size.width); vi.stubGlobal('innerHeight', size.height);
      window.dispatchEvent(new Event('resize'));
    };
    try {
      changeViewport(vp);
      const id = os.openApp('studio3d');
      const win = () => useOSStore.getState().windows.find(w => w.id === id)!;
      os.resizeWindow(id, original); os.toggleMaximize(id);
      changeViewport(small);
      expect(win()).toMatchObject({ rect: desktopBounds(small), restoreRect: original });
      changeViewport(vp); os.toggleMaximize(id);
      expect(win().rect).toEqual(original);
      os.toggleMaximize(id); changeViewport(small); os.toggleMaximize(id);
      expect(win().rect).toEqual(clampWindow(original, APP_MANIFESTS.studio3d.minSize, small));
      // This resize makes the maximized bounds momentarily identical to a genuine saved rectangle.
      const intermediate = { width: 811, height: 601 };
      const savedAtEdge = desktopBounds(intermediate);
      changeViewport(vp); os.resizeWindow(id, savedAtEdge); os.toggleMaximize(id);
      changeViewport(intermediate); changeViewport(vp); os.toggleMaximize(id);
      expect(win().rect).toEqual(savedAtEdge);
    } finally {
      useOSStore.setState(useOSStore.getInitialState(), true);
      vi.unstubAllGlobals();
    }
  });

  it.each(['missing', 'copy of maximized rect'])('recovers a %s restore rectangle for buttons and drags', damage => {
    for (const action of ['toggle', 'unsnap', 'move']) {
      const store = createOSStore(null), os = store.getState();
      const id = os.openApp('studio3d', { viewport: vp });
      os.toggleMaximize(id, vp);
      store.setState(s => ({ windows: s.windows.map(w => ({ ...w, restoreRect: damage === 'missing' ? undefined : { ...w.rect } })) }));
      const fallback = initialRect(APP_MANIFESTS.studio3d, 0, vp);
      if (action === 'toggle') os.toggleMaximize(id, vp);
      if (action === 'unsnap') os.snapWindow(id, 'none', vp);
      if (action === 'move') os.moveWindow(id, 72, 80, vp);
      const expected = action === 'move' ? { ...fallback, x: 72, y: 80 } : fallback;
      expect(store.getState().windows[0]).toMatchObject({ maximized: false, snapZone: 'none', rect: expected });
    }
  });

  it('focuses only visible windows on the active workspace', () => {
    const store = createOSStore(null), os = store.getState();
    const a = os.openApp('terminal'), b = os.openApp('monitor'), c = os.openApp('about', { workspace: 2 });
    os.setWorkspace(1); expect(store.getState().focusedWindowId).toBe(b);
    os.toggleMinimize(b); expect(store.getState().focusedWindowId).toBe(a);
    os.focusWindow(c); expect(store.getState().activeWorkspace).toBe(2);
    os.restoreWindow(b); expect(store.getState()).toMatchObject({ activeWorkspace: 1, focusedWindowId: b });
    os.closeWindow(b); expect(store.getState().focusedWindowId).toBe(a);
    os.closeWindow(a); expect(store.getState().focusedWindowId).toBeNull();
  });
});

describe('persistent virtual filesystem', () => {
  it('seeds readable notes, documentation and four applicable presets', () => {
    const os = createOSStore(null).getState();
    expect(os.currentCwd).toBe(HOME_PATH);
    expect(os.getVFSNode('shaders/caustics.glsl')?.content).toContain('float caustic');
    expect(os.getVFSNode('docs/field-guide.md')?.ext).toBe('md');
    expect(os.listVFSDirectory('presets').map(n => n.name).sort()).toEqual(Object.keys(LIGHTING_PRESETS).map(id => id + '.prism').sort());
    for (const file of os.listVFSDirectory('presets')) {
      expect(createSceneStore().getState().applyPrismFileContent(file.content!)).toEqual({ ok: true, appliedPreset: file.name.split('.')[0] });
    }
  });

  it.each([['solar','helios'], ['nebula','vessel'], ['obsidian','reactor'], ['astral','astrolabe']])(
    'applies the %s file together with the %s studio model', (preset, model) => {
      const file = createOSStore(null).getState().getVFSNode('presets/' + preset + '.prism')!;
      const scene = createSceneStore();
      scene.getState().setStudioModel(model === 'reactor' ? 'helios' : 'reactor');
      expect(JSON.parse(file.content!).studioModel).toBe(model);
      expect(scene.getState().applyPrismFileContent(file.content!).ok).toBe(true);
      expect(scene.getState()).toMatchObject({ lighting: { preset }, studio: { activeModel: model } });
    });

  it('upgrades only untouched shipped preset contents in a previously saved filesystem', () => {
    const nodes = createSeedVFS();
    const path = (name: string) => HOME_PATH + '/presets/' + name + '.prism';
    for (const name of Object.keys(LIGHTING_PRESETS)) {
      const payload = JSON.parse(nodes[path(name)].content!);
      delete payload.studioModel;
      nodes[path(name)].content = JSON.stringify(payload, null, 2);
    }
    nodes[path('solar')].content = '{"preset":"solar","bloomIntensity":0.4}';
    nodes[path('nebula')].updatedAt = '2026-02-01T00:00:00Z';
    delete nodes[path('obsidian')];
    localStorage.setItem(VFS_STORAGE_KEY, JSON.stringify({ version: 1, entries: Object.values(nodes) }));
    const os = createOSStore(localStorage).getState();
    expect(JSON.parse(os.getVFSNode(path('astral'))!.content!).studioModel).toBe('astrolabe');
    expect(os.getVFSNode(path('solar'))?.content).toBe(nodes[path('solar')].content);
    expect(os.getVFSNode(path('nebula'))?.content).toBe(nodes[path('nebula')].content);
    expect(os.getVFSNode(path('obsidian'))).toBeUndefined();
  });

  it('persists edits and deletion across reloads and repairs cwd after recursive deletion', () => {
    const store = createOSStore(localStorage), os = store.getState();
    expect(os.createVFSNode('.', 'new folder', 'folder').ok).toBe(true);
    os.setCwd('new folder'); expect(os.createVFSNode('.', 'hello.txt', 'file', 'one').ok).toBe(true);
    expect(os.updateVFSFile('./hello.txt', 'two').ok).toBe(true);
    const fresh = createOSStore(localStorage).getState();
    expect(fresh.getVFSNode('~/new folder/../new folder/hello.txt')?.content).toBe('two');
    expect(os.deleteVFSNode('~/new folder').ok).toBe(true);
    expect(store.getState().currentCwd).toBe(HOME_PATH);
    expect(createOSStore(localStorage).getState().getVFSNode('new folder/hello.txt')).toBeUndefined();
    expect(os.deleteVFSNode('/').ok).toBe(false);
  });

  it('keeps state intact on invalid operations, duplicate names, and quota errors', () => {
    const store = createOSStore({ getItem: () => null, setItem: () => { throw Error('quota'); } });
    const os = store.getState(), before = os.vfsNodes;
    expect(os.createVFSNode('.', '../escape', 'file').ok).toBe(false);
    expect(os.createVFSNode('.', 'presets', 'file').ok).toBe(false);
    expect(os.updateVFSFile('missing', '').ok).toBe(false);
    expect(os.createVFSNode('.', 'ok.txt', 'file').ok).toBe(false);
    expect(store.getState().vfsNodes).toBe(before);
  });

  it('preserves changes saved by another open desktop between local writes', () => {
    const a = createOSStore(localStorage).getState(), b = createOSStore(localStorage).getState();
    expect(a.createVFSNode('.', 'alpha.txt', 'file', 'A').ok).toBe(true);
    expect(b.createVFSNode('.', 'beta.txt', 'file', 'B').ok).toBe(true);
    expect(a.updateVFSFile('beta.txt', 'updated').ok).toBe(true);
    const fresh = createOSStore(localStorage).getState();
    expect(fresh.getVFSNode('alpha.txt')?.content).toBe('A');
    expect(fresh.getVFSNode('beta.txt')?.content).toBe('updated');
  });

  it('recovers from malformed snapshots', () => {
    for (const value of ['bad json', '{"version":1,"entries":[]}', '{"version":1,"entries":[null]}']) {
      localStorage.setItem(VFS_STORAGE_KEY, value);
      expect(createOSStore(localStorage).getState().getVFSNode('presets/solar.prism')?.ext).toBe('prism');
    }
  });
});

describe('scene and terminal', () => {
  it('validates an entire preset before changing lighting or studio', () => {
    const store = createSceneStore(), scene = store.getState();
    for (const text of ['[]', '{}', '{', '{"preset":"solar","studioModel":"typo"}', '{"preset":["solar"]}',
      '{"preset":"solar","bloomIntensity":null}', '{"cameraPreset":"missing"}']) {
      expect(scene.applyPrismFileContent(text).ok).toBe(false); expect(store.getState()).toBe(scene);
    }
    expect(scene.applyPrismFileContent('{"preset":"nebula","bloomIntensity":0,"studioModel":"vessel"}').ok).toBe(true);
    expect(store.getState().lighting).toMatchObject({ preset: 'nebula', bloomIntensity: 0 });
    expect(store.getState().studio.activeModel).toBe('vessel');
    scene.triggerPulse(0.6); expect(store.getState()).toMatchObject({ pulseNonce: 1, pulseIntensity: 0.6 });
  });

  it('handles quoted paths, empty text, independent commands and argument errors', () => {
    const os = createOSStore(null), scene = createSceneStore();
    const run = (s: string) => executeCommand(s, os.getState(), scene.getState());
    expect(run('mkdir "field notes"').ok).toBe(true); expect(run("cd 'field notes'").ok).toBe(true);
    expect(run('write draft.txt "hello prism"').ok).toBe(true); expect(run('cat draft.txt').output).toBe('hello prism');
    expect(run('write draft.txt ""').ok).toBe(true); expect(run('cat draft.txt').output).toBe('');
    expect(run('theme solar').ok).toBe(true); expect(run('bloom nope').ok).toBe(false);
    expect(run('camera orbit').ok).toBe(true); expect(run('theme nebula extra').ok).toBe(false);
    expect(run('cat "unfinished').ok).toBe(false);
    expect(scene.getState().lighting).toMatchObject({ preset: 'solar', cameraPreset: 'orbit' });
    expect(run('clear').clear).toBe(true);
  });

  it('completes commands, enumerations, nested paths, and escaped names', () => {
    const os = createOSStore(null).getState(); os.createVFSNode('.', 'field notes', 'folder');
    expect(completeCommand('the', os).input).toBe('theme ');
    expect(completeCommand('theme n', os).input).toBe('theme nebula ');
    expect(completeCommand('model ', os).options).toEqual(['astrolabe', 'helios', 'reactor', 'vessel']);
    expect(completeCommand('model re', os).input).toBe('model reactor ');
    expect(completeCommand('cd fie', os).input).toBe('cd field\\ notes/');
    expect(completeCommand('apply ~/presets/sol', os).input).toBe('apply ~/presets/solar.prism ');
    expect(completeCommand('cd ~/shaders/', os).options).toEqual([]);
  });

  it('switches and queries all studio models without mutating state on invalid commands', () => {
    const os = createOSStore(null).getState(), scene = createSceneStore();
    const run = (s: string) => executeCommand(s, os, scene.getState());
    for (const id of ['helios', 'vessel', 'reactor', 'astrolabe']) {
      expect(run('model ' + id)).toEqual({ ok: true, output: id });
      expect(run('model').output).toBe(id);
      expect(scene.getState().studio.activeModel).toBe(id);
    }
    const before = scene.getState();
    expect(run('model unknown').ok).toBe(false);
    expect(run('model helios reactor').ok).toBe(false);
    expect(scene.getState()).toBe(before);
    expect(run('help model').output).toContain('reactor');
  });
});
