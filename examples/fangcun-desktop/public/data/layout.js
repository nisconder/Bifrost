export function readWindowLayout(layout, tree) {
  if (!Array.isArray(layout?.windows)) return null;
  const windows = layout.windows.filter(win => {
    if (!win || typeof win.id !== 'string') return false;
    if (win.appId === 'files' || win.appId === 'terminal') return win.id === win.appId;
    return win.appId === 'notes' && win.id.startsWith('note:') && tree.nodes.get(win.id.slice(5))?.kind === 'text';
  });
  if (!Object.hasOwn(layout, 'active') || Object.hasOwn(layout, 'activeId')) return { ...layout, windows };

  // The first release stored unmaximized bounds as w/h, in stacking order.
  return {
    version: 1,
    activeId: layout.active,
    windows: windows.map((win, index) => {
      const rect = { x: win.x, y: win.y, width: win.w, height: win.h };
      return {
        id: win.id, appId: win.appId, title: win.title, ...rect, z: 21 + index,
        minimized: win.minimized, maximized: win.maximized,
        restoreRect: win.maximized ? { ...rect } : null
      };
    })
  };
}
