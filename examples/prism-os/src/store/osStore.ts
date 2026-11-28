/// <reference types="vite/client" />
import { create } from 'zustand';
import { APP_MANIFESTS, type AppId, type OSStoreState, type SnapZone, type VFSOperationResult,
  type ViewportSize, type WindowRect, type WindowState, type WorkspaceId } from '@/contracts';
import { clampWindow, initialRect, snapRect } from '@/kernel/geometry';
import { browserStorage, createNode, decodeVFS, deleteNode, HOME_PATH, listDirectory, loadVFS,
  parentPath, resolvePath, saveVFS, updateFile, VFS_STORAGE_KEY, type NodeMap, type VFSEdit, type VFSStorage } from '@/kernel/vfs';

let serial = 0;
function uniqueId(prefix: string) {
  return prefix + '-' + (globalThis.crypto?.randomUUID?.() ?? Date.now().toString(36) + '-' + ++serial);
}

function newWindow(appId: AppId, workspace: WorkspaceId, zIndex: number, count: number,
  viewport?: ViewportSize, title = APP_MANIFESTS[appId].title): WindowState {
  const app = APP_MANIFESTS[appId];
  return { id: uniqueId(appId), appId, title, workspace, zIndex, accentColor: app.accentColor,
    rect: initialRect(app, count, viewport), minimized: false, maximized: false, snapZone: 'none' };
}

function topVisible(windows: WindowState[], workspace: WorkspaceId) {
  let top: WindowState | undefined;
  for (const win of windows) {
    if (win.workspace === workspace && !win.minimized && (!top || win.zIndex > top.zIndex)) top = win;
  }
  return top?.id ?? null;
}

// GlassWindow reads the floating drag size from restoreRect even when un-maximizing returns to a split.
type ManagedWindow = WindowState & {
  beforeMaximize?: { zone: Exclude<SnapZone, 'maximize'>; floating: WindowRect };
};

function sameRect(a: WindowRect, b: WindowRect) {
  return a.x === b.x && a.y === b.y && a.width === b.width && a.height === b.height;
}

function floatingBounds(w: ManagedWindow, viewport?: ViewportSize): WindowRect {
  const saved = !w.maximized && w.snapZone === 'none' ? w.rect : w.restoreRect;
  if (saved && saved.width > 0 && saved.height > 0 && [saved.x, saved.y, saved.width, saved.height].every(Number.isFinite)) {
    // A viewport resize can temporarily make a legitimate saved window exactly fill the desktop.
    if (w.beforeMaximize && sameRect(saved, w.beforeMaximize.floating)) return saved;
    const copiesMaximizedWindow = (w.maximized || w.snapZone === 'maximize') && sameRect(saved, w.rect);
    if (!copiesMaximizedWindow && !sameRect(saved, snapRect('maximize', viewport))) return saved;
  }
  return initialRect(APP_MANIFESTS[w.appId], 0, viewport);
}

function changeSnap(w: ManagedWindow, zone: SnapZone, viewport?: ViewportSize): ManagedWindow {
  const floating = floatingBounds(w, viewport);
  const previousZone = w.snapZone === 'maximize' ? w.beforeMaximize?.zone ?? 'none' : w.snapZone;
  return {
    ...w,
    snapZone: zone,
    maximized: zone === 'maximize',
    beforeMaximize: zone === 'maximize' ? { zone: previousZone, floating } : undefined,
    restoreRect: zone === 'none' ? undefined : floating,
    rect: zone === 'none'
      ? clampWindow(floating, APP_MANIFESTS[w.appId].minSize, viewport)
      : snapRect(zone, viewport),
  };
}

export function createOSStore(storage: VFSStorage | null = browserStorage()) {
  return create<OSStoreState>((set, get) => {
    function editWindow(id: string, change: (win: ManagedWindow) => ManagedWindow) {
      set(s => ({ windows: s.windows.map(w => w.id === id ? change(w) : w) }));
    }

    function focus(id: string) {
      const s = get(), target = s.windows.find(w => w.id === id);
      if (!target || (s.focusedWindowId === id && !target.minimized && s.activeWorkspace === target.workspace)) return;
      set({ activeWorkspace: target.workspace, focusedWindowId: id, nextZIndex: s.nextZIndex + 1,
        windows: s.windows.map(w => w.id === id ? { ...w, minimized: false, zIndex: s.nextZIndex } : w) });
    }

    function absolute(path: string) { return resolvePath(path, get().currentCwd); }

    function commit(change: (nodes: NodeMap) => VFSEdit): VFSOperationResult {
      try {
        // A second open desktop may have committed a file since this store last saved.
        const latest = storage ? decodeVFS(storage.getItem(VFS_STORAGE_KEY)) : get().vfsNodes;
        const edit = change(latest);
        if ('error' in edit) return { ok: false, error: edit.error };
        saveVFS(storage, edit.nodes);
        let cwd = get().currentCwd;
        while (!edit.nodes[cwd] && cwd !== '/') cwd = parentPath(cwd);
        set({ vfsNodes: edit.nodes, currentCwd: cwd });
        return { ok: true, path: edit.path };
      } catch { return { ok: false, error: 'Storage unavailable. Changes could not be saved.' }; }
    }

    return {
      booted: false, activeWorkspace: 1, spotlightOpen: false, missionControlOpen: false,
      windows: [], focusedWindowId: null, nextZIndex: 10, notifications: [],
      vfsNodes: loadVFS(storage), currentCwd: HOME_PATH,
      setBooted: booted => set({ booted }),
      setWorkspace: activeWorkspace => set(s => ({ activeWorkspace, focusedWindowId: topVisible(s.windows, activeWorkspace) })),
      setMissionControl: missionControlOpen => set({ missionControlOpen }),
      toggleMissionControl: () => set(s => ({ missionControlOpen: !s.missionControlOpen })),
      setSpotlight: spotlightOpen => set({ spotlightOpen }),
      toggleSpotlight: () => set(s => ({ spotlightOpen: !s.spotlightOpen })),
      openApp: (appId, options = {}) => {
        const s = get(), workspace = options.workspace ?? s.activeWorkspace;
        const count = s.windows.filter(w => w.workspace === workspace).length;
        const win = newWindow(appId, workspace, s.nextZIndex, count, options.viewport, options.title);
        set({ windows: [...s.windows, win], activeWorkspace: workspace, focusedWindowId: win.id,
          nextZIndex: s.nextZIndex + 1, missionControlOpen: false });
        return win.id;
      },
      closeWindow: id => set(s => {
        const windows = s.windows.filter(w => w.id !== id);
        return { windows, focusedWindowId: s.focusedWindowId === id ? topVisible(windows, s.activeWorkspace) : s.focusedWindowId };
      }),
      focusWindow: focus,
      restoreWindow: focus,
      toggleMinimize: id => {
        const win = get().windows.find(w => w.id === id);
        if (!win) return;
        if (win.minimized) { focus(id); return; }
        set(s => {
          const windows = s.windows.map(w => w.id === id ? { ...w, minimized: true } : w);
          return { windows, focusedWindowId: s.focusedWindowId === id ? topVisible(windows, s.activeWorkspace) : s.focusedWindowId };
        });
      },
      moveWindow: (id, x, y, viewport) => editWindow(id, w => {
        const rect = !w.maximized && w.snapZone === 'none' ? w.rect : floatingBounds(w, viewport);
        return { ...w, rect: clampWindow({ ...rect, x, y }, APP_MANIFESTS[w.appId].minSize, viewport),
          restoreRect: undefined, beforeMaximize: undefined, maximized: false, snapZone: 'none' };
      }),
      resizeWindow: (id, rect, viewport) => editWindow(id, w => ({
        ...w, rect: clampWindow(rect, APP_MANIFESTS[w.appId].minSize, viewport),
        restoreRect: undefined, beforeMaximize: undefined, maximized: false, snapZone: 'none',
      })),
      toggleMaximize: (id, viewport) => editWindow(id, w => {
        const maximized = w.maximized || w.snapZone === 'maximize';
        return changeSnap(w, maximized ? w.beforeMaximize?.zone ?? 'none' : 'maximize', viewport);
      }),
      snapWindow: (id, zone, viewport) => editWindow(id, w => changeSnap(w, zone, viewport)),
      pushNotification: item => {
        const id = uniqueId('notice');
        set(s => ({ notifications: [...s.notifications, { ...item, id, createdAt: Date.now() }] }));
        return id;
      },
      dismissNotification: id => set(s => ({ notifications: s.notifications.filter(n => n.id !== id) })),
      setCwd: path => {
        const currentCwd = absolute(path);
        if (get().vfsNodes[currentCwd]?.type === 'folder') set({ currentCwd });
      },
      getVFSNode: path => get().vfsNodes[absolute(path)],
      listVFSDirectory: path => listDirectory(get().vfsNodes, absolute(path)),
      createVFSNode: (parent, name, type, content) => commit(nodes => createNode(nodes, absolute(parent), name, type, content)),
      updateVFSFile: (path, content) => commit(nodes => updateFile(nodes, absolute(path), content)),
      deleteVFSNode: path => commit(nodes => deleteNode(nodes, absolute(path))),
      resetDemoDesktop: viewport => {
        // Keep the entrance clear for the optical scene and place instruments in the other workspaces.
        const windows = [newWindow('studio3d', 2, 10, 0, viewport), newWindow('monitor', 3, 11, 0, viewport)];
        set({ windows, activeWorkspace: 1, focusedWindowId: null, nextZIndex: 12,
          spotlightOpen: false, missionControlOpen: false, notifications: [] });
      },
    };
  });
}

export const useOSStore = createOSStore();

if (typeof window !== 'undefined') {
  const fitDesktop = () => useOSStore.setState(s => ({
    windows: s.windows.map(w => w.snapZone === 'none' && !w.maximized
      ? { ...w, rect: clampWindow(w.rect, APP_MANIFESTS[w.appId].minSize) }
      : changeSnap(w, w.maximized ? 'maximize' : w.snapZone)),
  }));
  window.addEventListener('resize', fitDesktop);
  import.meta.hot?.dispose(() => window.removeEventListener('resize', fitDesktop));
}
