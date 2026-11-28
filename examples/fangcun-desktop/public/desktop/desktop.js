const DEFAULT_TITLES = {
  files: '文件管理器',
  notes: '便笺',
  terminal: '命令终端'
};

const DESKTOP_APPS = [
  { appId: 'files', label: '文件管理器' },
  { appId: 'notes', label: '便笺' },
  { appId: 'terminal', label: '终端' }
];

const RESIZE_DIRS = ['n', 's', 'w', 'e', 'nw', 'ne', 'sw', 'se'];
const MIN_W = 260;
const MIN_H = 180;
const NARROW_BREAKPOINT = 640;

function svgUri(svg) {
  return 'data:image/svg+xml;utf8,' + encodeURIComponent(svg);
}

const ICONS = {
  files: svgUri(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" shape-rendering="crispEdges">
    <rect x="2" y="4" width="8" height="2" fill="#1e2528"/>
    <rect x="1" y="6" width="2" height="14" fill="#1e2528"/>
    <rect x="10" y="6" width="11" height="2" fill="#1e2528"/>
    <rect x="21" y="8" width="2" height="12" fill="#1e2528"/>
    <rect x="2" y="20" width="20" height="2" fill="#1e2528"/>
    <rect x="3" y="6" width="7" height="3" fill="#e6b85c"/>
    <rect x="3" y="8" width="18" height="3" fill="#c98648"/>
    <rect x="4" y="7" width="5" height="1" fill="#f7e3a1"/>
    <rect x="3" y="10" width="18" height="10" fill="#e6b85c"/>
    <rect x="3" y="10" width="18" height="2" fill="#f7e3a1"/>
    <rect x="19" y="12" width="2" height="8" fill="#c98648"/>
    <rect x="3" y="19" width="18" height="1" fill="#b06f35"/>
    <rect x="6" y="14" width="8" height="3" fill="#ece4d2"/>
    <rect x="7" y="15" width="5" height="1" fill="#1e2528"/>
  </svg>`),
  notes: svgUri(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" shape-rendering="crispEdges">
    <rect x="4" y="2" width="14" height="2" fill="#1e2528"/>
    <rect x="3" y="4" width="2" height="17" fill="#1e2528"/>
    <rect x="17" y="4" width="2" height="17" fill="#1e2528"/>
    <rect x="4" y="20" width="14" height="2" fill="#1e2528"/>
    <rect x="5" y="4" width="12" height="16" fill="#ece4d2"/>
    <rect x="5" y="4" width="12" height="3" fill="#c98648"/>
    <rect x="7" y="3" width="1" height="3" fill="#1e2528"/>
    <rect x="11" y="3" width="1" height="3" fill="#1e2528"/>
    <rect x="15" y="3" width="1" height="3" fill="#1e2528"/>
    <rect x="7" y="10" width="7" height="1" fill="#4c6866"/>
    <rect x="7" y="13" width="8" height="1" fill="#4c6866"/>
    <rect x="7" y="16" width="5" height="1" fill="#4c6866"/>
    <rect x="18" y="8" width="2" height="2" fill="#1e2528"/>
    <rect x="16" y="10" width="3" height="2" fill="#294da0"/>
    <rect x="14" y="12" width="3" height="2" fill="#294da0"/>
    <rect x="12" y="14" width="3" height="2" fill="#c98648"/>
    <rect x="11" y="16" width="2" height="2" fill="#1e2528"/>
  </svg>`),
  terminal: svgUri(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" shape-rendering="crispEdges">
    <rect x="2" y="3" width="20" height="2" fill="#1e2528"/>
    <rect x="1" y="5" width="2" height="13" fill="#1e2528"/>
    <rect x="21" y="5" width="2" height="13" fill="#1e2528"/>
    <rect x="2" y="17" width="20" height="2" fill="#1e2528"/>
    <rect x="3" y="5" width="18" height="12" fill="#dfdcd0"/>
    <rect x="3" y="5" width="18" height="1" fill="#f6f3e8"/>
    <rect x="5" y="7" width="14" height="8" fill="#1e2528"/>
    <rect x="7" y="9" width="1" height="1" fill="#ece4d2"/>
    <rect x="8" y="10" width="1" height="1" fill="#ece4d2"/>
    <rect x="9" y="11" width="1" height="1" fill="#ece4d2"/>
    <rect x="8" y="12" width="1" height="1" fill="#ece4d2"/>
    <rect x="7" y="13" width="1" height="1" fill="#ece4d2"/>
    <rect x="11" y="13" width="4" height="1" fill="#c98648"/>
    <rect x="9" y="19" width="6" height="2" fill="#7a7d72"/>
    <rect x="6" y="21" width="12" height="2" fill="#1e2528"/>
    <rect x="7" y="21" width="10" height="1" fill="#dfdcd0"/>
  </svg>`),
  fangcun: svgUri(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" shape-rendering="crispEdges">
    <rect x="1" y="1" width="14" height="14" fill="#1e2528"/>
    <rect x="2" y="2" width="5" height="5" fill="#294da0"/>
    <rect x="9" y="2" width="5" height="5" fill="#c98648"/>
    <rect x="2" y="9" width="5" height="5" fill="#ece4d2"/>
    <rect x="9" y="9" width="5" height="5" fill="#4c6866"/>
  </svg>`),
  desktop: svgUri(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" shape-rendering="crispEdges">
    <rect x="2" y="4" width="20" height="15" fill="#1e2528"/>
    <rect x="3" y="5" width="18" height="11" fill="#4c6866"/>
    <rect x="12" y="7" width="6" height="6" fill="#ece4d2"/>
    <rect x="3" y="16" width="18" height="2" fill="#dfdcd0"/>
    <rect x="9" y="19" width="6" height="2" fill="#1e2528"/>
  </svg>`)
};

function glyphSvg(kind) {
  if (kind === 'min') {
    return '<svg viewBox="0 0 12 12" shape-rendering="crispEdges" aria-hidden="true"><rect x="2" y="8" width="8" height="2" fill="currentColor"/></svg>';
  }
  if (kind === 'max') {
    return '<svg viewBox="0 0 12 12" shape-rendering="crispEdges" aria-hidden="true"><path d="M2 2h8v8H2V2zm1 2v5h6V4H3z" fill="currentColor"/></svg>';
  }
  if (kind === 'restore') {
    return '<svg viewBox="0 0 12 12" shape-rendering="crispEdges" aria-hidden="true"><path d="M4 2h6v6H8v2H2V4h2V2zm1 1v1h3v3h1V3H5zM3 5v4h4V5H3z" fill="currentColor"/></svg>';
  }
  return '<svg viewBox="0 0 12 12" shape-rendering="crispEdges" aria-hidden="true"><path d="M2 2h2l2 2 2-2h2v2L8 6l2 2v2H8L6 8l-2 2H2V8l2-2-2-2V2z" fill="currentColor"/></svg>';
}

function makeEl(tag, className, attrs) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (attrs) {
    for (const [k, v] of Object.entries(attrs)) {
      if (v !== undefined && v !== null) node.setAttribute(k, String(v));
    }
  }
  return node;
}

function hasOpenModalDialog() {
  try {
    if (document.querySelector('dialog:modal')) return true;
  } catch {
    // Fallback for environments without :modal selector support.
  }
  return Boolean(document.activeElement?.closest?.('dialog[open]'));
}

function isElementFocusable(el) {
  if (!el || el.disabled || el.hidden || el.type === 'hidden') return false;
  if (el.closest('[hidden], [inert]')) return false;
  if (typeof window.getComputedStyle === 'function') {
    const style = window.getComputedStyle(el);
    if (style && (style.display === 'none' || style.visibility === 'hidden')) return false;
  }
  return true;
}

export function createDesktop(root, callbacks = {}) {
  const { onLaunch, onMount, onChange, beforeClose, onClose } = callbacks;

  const shellEl = makeEl('div', 'fcd-shell', { role: 'application', 'aria-label': '方寸桌面' });
  const stageEl = makeEl('main', 'fcd-stage', { 'aria-label': '桌面工作区' });
  const studioMark = makeEl('div', 'fcd-studio-mark', { 'aria-hidden': 'true' });
  studioMark.textContent = '方寸工作室 · FANGCUN';

  const iconsEl = makeEl('nav', 'fcd-icons', { 'aria-label': '桌面图标' });
  const windowsEl = makeEl('div', 'fcd-windows');

  const startMenuEl = makeEl('div', 'fcd-start-menu', {
    id: 'fcd-start-menu',
    role: 'menu',
    'aria-label': '开始菜单',
    hidden: ''
  });
  const startBanner = makeEl('div', 'fcd-start-banner', { 'aria-hidden': 'true' });
  startBanner.textContent = '方寸桌面';
  const startItemsEl = makeEl('div', 'fcd-start-items');
  startMenuEl.append(startBanner, startItemsEl);

  const taskbarEl = makeEl('footer', 'fcd-taskbar', { role: 'toolbar', 'aria-label': '任务栏' });
  const startBtn = makeEl('button', 'fcd-start-btn', {
    type: 'button',
    'aria-haspopup': 'menu',
    'aria-expanded': 'false',
    'aria-controls': 'fcd-start-menu'
  });
  const startLogo = makeEl('img', '', { src: ICONS.fangcun, alt: '' });
  const startText = document.createElement('span');
  startText.textContent = '开始';
  startBtn.append(startLogo, startText);

  const dividerEl = makeEl('div', 'fcd-divider', { 'aria-hidden': 'true' });
  const taskListEl = makeEl('div', 'fcd-task-list', { role: 'group', 'aria-label': '已打开窗口' });
  const trayEl = makeEl('div', 'fcd-tray');
  const clockEl = makeEl('time', 'fcd-clock', { 'aria-label': '当前时间' });
  trayEl.append(clockEl);

  taskbarEl.append(startBtn, dividerEl, taskListEl, trayEl);
  stageEl.append(studioMark, iconsEl, windowsEl);
  shellEl.append(stageEl, startMenuEl, taskbarEl);
  root.replaceChildren(shellEl);

  const windows = new Map();
  const order = [];
  let activeId = null;
  let zCounter = 20;
  let openCascade = 0;
  let lastIconPointerType = 'mouse';

  function isNarrow() {
    return shellEl.classList.contains('is-narrow');
  }

  function stageSize() {
    return {
      w: Math.max(320, stageEl.clientWidth || root.clientWidth || window.innerWidth || 1280),
      h: Math.max(240, stageEl.clientHeight || (root.clientHeight - 40) || (window.innerHeight - 40) || 720)
    };
  }

  function updateViewportClass() {
    const width = shellEl.clientWidth || root.clientWidth || window.innerWidth;
    const narrow = width > 0 && width <= NARROW_BREAKPOINT;
    const wasNarrow = isNarrow();
    shellEl.classList.toggle('is-narrow', narrow);

    if (narrow) {
      syncAllVisualStates();
      if (!wasNarrow && activeId) {
        const active = document.activeElement;
        const inHiddenWindow = active && [...windows.values()].some(
          rec => rec.id !== activeId && rec.el.contains(active)
        );
        if (inHiddenWindow) {
          focusWindowElement(windows.get(activeId));
        }
      }
      return;
    }

    for (const rec of windows.values()) {
      if (rec.maximized) {
        applyMaxGeometry(rec);
      } else {
        const clamped = clampRect(rec);
        rec.x = clamped.x;
        rec.y = clamped.y;
        rec.width = clamped.width;
        rec.height = clamped.height;
        applyRect(rec);
      }
    }
    syncAllVisualStates();
  }

  function clampRect(rect) {
    const { w: sw, h: sh } = stageSize();
    const width = Math.max(Math.min(MIN_W, sw), Math.min(rect.width, sw));
    const height = Math.max(Math.min(MIN_H, sh), Math.min(rect.height, sh));
    const x = Math.max(0, Math.min(rect.x, Math.max(0, sw - width)));
    const y = Math.max(0, Math.min(rect.y, Math.max(0, sh - height)));
    return { x, y, width, height };
  }

  function defaultRect(appId) {
    const { w: sw, h: sh } = stageSize();
    if (appId === 'files' && windows.size === 0) {
      // Keep the right-side floppy & pencil wallpaper clearly visible on first open.
      const width = Math.min(516, Math.max(320, Math.round(sw * 0.41)));
      const height = Math.min(440, Math.max(260, Math.round(sh * 0.64)));
      const x = Math.min(118, Math.max(16, Math.round(sw * 0.092)));
      const y = Math.min(28, Math.max(12, Math.round(sh * 0.04)));
      return clampRect({ x, y, width, height });
    }
    const step = (openCascade++ % 6) * 26;
    if (appId === 'notes') {
      return clampRect({
        x: 168 + step,
        y: 52 + step,
        width: Math.min(460, Math.max(300, Math.round(sw * 0.36))),
        height: Math.min(420, Math.max(250, Math.round(sh * 0.58)))
      });
    }
    if (appId === 'terminal') {
      return clampRect({
        x: 204 + step,
        y: 86 + step,
        width: Math.min(540, Math.max(320, Math.round(sw * 0.42))),
        height: Math.min(360, Math.max(240, Math.round(sh * 0.50)))
      });
    }
    return clampRect({
      x: 148 + step,
      y: 44 + step,
      width: Math.min(520, Math.max(320, Math.round(sw * 0.42))),
      height: Math.min(420, Math.max(260, Math.round(sh * 0.58)))
    });
  }

  function applyRect(rec) {
    rec.el.style.left = Math.round(rec.x) + 'px';
    rec.el.style.top = Math.round(rec.y) + 'px';
    rec.el.style.width = Math.round(rec.width) + 'px';
    rec.el.style.height = Math.round(rec.height) + 'px';
  }

  function applyMaxGeometry(rec) {
    const { w: sw, h: sh } = stageSize();
    rec.el.style.left = '0px';
    rec.el.style.top = '0px';
    rec.el.style.width = sw + 'px';
    rec.el.style.height = sh + 'px';
  }

  function syncWindowVisualState(rec) {
    const narrow = isNarrow();
    const isActive = rec.id === activeId && !rec.minimized;
    const narrowHidden = narrow && !rec.minimized && !isActive;
    const hidden = rec.minimized || narrowHidden;

    rec.el.classList.toggle('is-active', isActive);
    rec.el.classList.toggle('is-minimized', rec.minimized);
    rec.el.classList.toggle('is-narrow-hidden', narrowHidden);
    rec.el.classList.toggle('is-maximized', rec.maximized);
    rec.el.setAttribute('aria-hidden', hidden ? 'true' : 'false');
    rec.el.inert = hidden;
    rec.el.style.zIndex = String(rec.z);

    rec.taskBtn.classList.toggle('is-active', isActive);
    rec.taskBtn.classList.toggle('is-minimized', rec.minimized);
    rec.taskBtn.setAttribute('aria-pressed', isActive ? 'true' : 'false');

    rec.maxBtn.innerHTML = glyphSvg(rec.maximized ? 'restore' : 'max');
    const maxLabel = rec.maximized ? '还原窗口' : '最大化窗口';
    rec.maxBtn.title = maxLabel;
    rec.maxBtn.setAttribute('aria-label', maxLabel);
  }

  function syncAllVisualStates() {
    for (const rec of windows.values()) {
      syncWindowVisualState(rec);
    }
  }

  function focusWindowElement(rec) {
    if (!rec || rec.minimized || hasOpenModalDialog()) return;
    if (isNarrow() && rec.id !== activeId) return;
    const active = document.activeElement;
    if (active && rec.el.contains(active)) return;
    const candidates = rec.body.querySelectorAll('[autofocus], input, textarea, [tabindex="0"]');
    for (const candidate of candidates) {
      if (!isElementFocusable(candidate)) continue;
      candidate.focus({ preventScroll: true });
      if (rec.el.contains(document.activeElement)) return;
    }
    rec.el.focus({ preventScroll: true });
  }

  function topVisibleId(excludeId = null) {
    let best = null;
    for (const rec of windows.values()) {
      if (rec.id === excludeId || rec.minimized) continue;
      if (!best || rec.z > best.z) best = rec;
    }
    return best ? best.id : null;
  }

  function notifyChange() {
    onChange?.();
  }

  function setStartMenuOpen(open) {
    startMenuEl.hidden = !open;
    startBtn.classList.toggle('is-open', open);
    startBtn.setAttribute('aria-expanded', open ? 'true' : 'false');
  }

  function toggleStartMenu() {
    const next = startMenuEl.hidden;
    setStartMenuOpen(next);
    if (next) {
      startItemsEl.querySelector('.fcd-menu-item')?.focus({ preventScroll: true });
    }
  }

  function selectIcon(targetBtn) {
    for (const btn of iconsEl.querySelectorAll('.fcd-icon-btn')) {
      btn.classList.toggle('is-selected', btn === targetBtn);
    }
  }

  function launchApp(appId) {
    setStartMenuOpen(false);
    onLaunch?.(appId);
  }

  function minimizeAll() {
    setStartMenuOpen(false);
    let changed = false;
    for (const rec of windows.values()) {
      if (!rec.minimized) {
        rec.minimized = true;
        changed = true;
      }
    }
    if (activeId !== null) {
      activeId = null;
      changed = true;
    }
    syncAllVisualStates();
    if (changed) notifyChange();
  }

  // Build desktop icons
  const iconButtons = DESKTOP_APPS.map(({ appId, label }) => {
    const btn = makeEl('button', 'fcd-icon-btn', {
      type: 'button',
      'data-app-id': appId,
      'aria-label': '打开' + label
    });
    const img = makeEl('img', '', { src: ICONS[appId] || ICONS.notes, alt: '' });
    const span = makeEl('span', 'fcd-icon-label');
    span.textContent = label;
    btn.append(img, span);

    btn.addEventListener('pointerdown', event => {
      lastIconPointerType = event.pointerType || 'mouse';
      selectIcon(btn);
    });
    btn.addEventListener('click', event => {
      selectIcon(btn);
      if (lastIconPointerType === 'touch' || isNarrow()) {
        launchApp(appId);
        return;
      }
      if (event.detail === 0) launchApp(appId);
    });
    btn.addEventListener('dblclick', () => {
      if (!isNarrow()) launchApp(appId);
    });
    btn.addEventListener('keydown', event => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        launchApp(appId);
        return;
      }
      const idx = iconButtons.indexOf(btn);
      if (event.key === 'ArrowDown' || event.key === 'ArrowRight') {
        event.preventDefault();
        const next = iconButtons[(idx + 1) % iconButtons.length];
        selectIcon(next);
        next.focus();
      } else if (event.key === 'ArrowUp' || event.key === 'ArrowLeft') {
        event.preventDefault();
        const prev = iconButtons[(idx - 1 + iconButtons.length) % iconButtons.length];
        selectIcon(prev);
        prev.focus();
      }
    });
    iconsEl.append(btn);
    return btn;
  });

  // Build start menu items
  const menuItems = [];
  for (const { appId, label } of DESKTOP_APPS) {
    const item = makeEl('button', 'fcd-menu-item', {
      type: 'button',
      role: 'menuitem',
      'data-app-id': appId
    });
    const img = makeEl('img', '', { src: ICONS[appId], alt: '' });
    const text = document.createElement('span');
    text.textContent = label;
    item.append(img, text);
    item.addEventListener('click', () => launchApp(appId));
    startItemsEl.append(item);
    menuItems.push(item);
  }
  startItemsEl.append(makeEl('div', 'fcd-menu-sep', { role: 'separator' }));
  const showDeskItem = makeEl('button', 'fcd-menu-item', {
    type: 'button',
    role: 'menuitem',
    'data-action': 'show-desktop'
  });
  const deskImg = makeEl('img', '', { src: ICONS.desktop, alt: '' });
  const deskText = document.createElement('span');
  deskText.textContent = '显示桌面';
  showDeskItem.append(deskImg, deskText);
  showDeskItem.addEventListener('click', minimizeAll);
  startItemsEl.append(showDeskItem);
  menuItems.push(showDeskItem);

  startMenuEl.addEventListener('keydown', event => {
    if (event.key === 'Escape') {
      event.preventDefault();
      setStartMenuOpen(false);
      startBtn.focus();
      return;
    }
    const idx = menuItems.indexOf(document.activeElement);
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      menuItems[(idx + 1) % menuItems.length].focus();
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      menuItems[(idx - 1 + menuItems.length) % menuItems.length].focus();
    }
  });

  startBtn.addEventListener('click', event => {
    event.stopPropagation();
    toggleStartMenu();
  });

  stageEl.addEventListener('pointerdown', event => {
    if (!event.target.closest('.fcd-icon-btn')) {
      selectIcon(null);
    }
  });

  function onGlobalPointerDown(event) {
    if (!startMenuEl.hidden && !event.target.closest('.fcd-start-menu') && !event.target.closest('.fcd-start-btn')) {
      setStartMenuOpen(false);
    }
  }
  document.addEventListener('pointerdown', onGlobalPointerDown, true);

  function onGlobalKeyDown(event) {
    if (!shellEl.isConnected) return;
    if (event.key !== 'F6' || event.ctrlKey || event.altKey || event.metaKey) return;
    if (event.defaultPrevented || hasOpenModalDialog()) return;

    const cycleIds = order.filter(id => {
      const rec = windows.get(id);
      return rec && !rec.minimized;
    });
    if (cycleIds.length === 0) return;

    event.preventDefault();
    setStartMenuOpen(false);

    const curIdx = activeId ? cycleIds.indexOf(activeId) : -1;
    let nextIdx;
    if (event.shiftKey) {
      nextIdx = curIdx >= 0
        ? (curIdx - 1 + cycleIds.length) % cycleIds.length
        : cycleIds.length - 1;
    } else {
      nextIdx = curIdx >= 0
        ? (curIdx + 1) % cycleIds.length
        : 0;
    }
    focusWindow(cycleIds[nextIdx]);
  }
  document.addEventListener('keydown', onGlobalKeyDown);

  function minimizeWindow(id) {
    const rec = windows.get(id);
    if (!rec || rec.minimized) return;
    rec.minimized = true;
    if (activeId === id) {
      activeId = topVisibleId(id);
    }
    syncAllVisualStates();
    if (activeId) focusWindowElement(windows.get(activeId));
    notifyChange();
  }

  function toggleMaximizeWindow(id) {
    const rec = windows.get(id);
    if (!rec || isNarrow()) return;
    if (!rec.maximized) {
      rec.restoreRect = { x: rec.x, y: rec.y, width: rec.width, height: rec.height };
      rec.maximized = true;
      applyMaxGeometry(rec);
    } else {
      rec.maximized = false;
      const base = rec.restoreRect || defaultRect(rec.appId);
      const clamped = clampRect(base);
      rec.x = clamped.x;
      rec.y = clamped.y;
      rec.width = clamped.width;
      rec.height = clamped.height;
      rec.restoreRect = null;
      applyRect(rec);
    }
    focusWindow(id, { silent: true });
    syncAllVisualStates();
    notifyChange();
  }

  function focusWindow(id, { silent = false, focusDom = true } = {}) {
    const rec = windows.get(id);
    if (!rec) return;
    const changed = activeId !== id || rec.minimized;
    rec.minimized = false;
    rec.z = ++zCounter;
    activeId = id;
    syncAllVisualStates();
    if (focusDom) focusWindowElement(rec);
    if (changed && !silent) notifyChange();
  }

  function attachDrag(rec, titleBarEl) {
    titleBarEl.addEventListener('pointerdown', event => {
      if (event.button !== 0 && event.pointerType === 'mouse') return;
      if (event.target.closest('.fcd-win-controls')) return;
      focusWindow(rec.id);
      if (isNarrow()) return;

      const startClientX = event.clientX;
      const startClientY = event.clientY;
      let startX = rec.x;
      let startY = rec.y;
      let moved = false;
      let unmaxed = false;
      const pointerId = event.pointerId;
      titleBarEl.setPointerCapture(pointerId);

      function onMove(moveEvent) {
        if (moveEvent.pointerId !== pointerId) return;
        const dx = moveEvent.clientX - startClientX;
        const dy = moveEvent.clientY - startClientY;
        if (!moved && Math.hypot(dx, dy) < 4) return;
        moved = true;

        if (rec.maximized && !unmaxed) {
          unmaxed = true;
          const base = rec.restoreRect || defaultRect(rec.appId);
          const stageBox = stageEl.getBoundingClientRect();
          const relX = (moveEvent.clientX - stageBox.left) / Math.max(1, stageBox.width);
          rec.maximized = false;
          rec.width = base.width;
          rec.height = base.height;
          rec.restoreRect = null;
          startX = Math.max(0, Math.round(moveEvent.clientX - stageBox.left - rec.width * relX));
          startY = Math.max(0, Math.round(moveEvent.clientY - stageBox.top - 15));
          syncWindowVisualState(rec);
        }

        const { w: sw, h: sh } = stageSize();
        const nextX = Math.max(-rec.width + 88, Math.min(sw - 88, startX + dx));
        const nextY = Math.max(0, Math.min(Math.max(0, sh - 34), startY + dy));
        rec.x = nextX;
        rec.y = nextY;
        applyRect(rec);
      }

      function onUp(upEvent) {
        if (upEvent.pointerId !== pointerId) return;
        titleBarEl.removeEventListener('pointermove', onMove);
        titleBarEl.removeEventListener('pointerup', onUp);
        titleBarEl.removeEventListener('pointercancel', onUp);
        if (titleBarEl.hasPointerCapture(pointerId)) {
          titleBarEl.releasePointerCapture(pointerId);
        }
        if (moved) notifyChange();
      }

      titleBarEl.addEventListener('pointermove', onMove);
      titleBarEl.addEventListener('pointerup', onUp);
      titleBarEl.addEventListener('pointercancel', onUp);
    });
  }

  function attachResize(rec, handleEl, dir) {
    handleEl.addEventListener('pointerdown', event => {
      if (event.button !== 0 && event.pointerType === 'mouse') return;
      if (rec.maximized || isNarrow()) return;
      event.stopPropagation();
      focusWindow(rec.id);

      const startClientX = event.clientX;
      const startClientY = event.clientY;
      const orig = { x: rec.x, y: rec.y, width: rec.width, height: rec.height };
      const { w: sw, h: sh } = stageSize();
      const pointerId = event.pointerId;
      let resized = false;
      handleEl.setPointerCapture(pointerId);

      function onMove(moveEvent) {
        if (moveEvent.pointerId !== pointerId) return;
        const dx = moveEvent.clientX - startClientX;
        const dy = moveEvent.clientY - startClientY;
        let { x, y, width, height } = orig;

        if (dir.includes('e')) {
          width = Math.max(MIN_W, Math.min(sw - x, orig.width + dx));
        }
        if (dir.includes('s')) {
          height = Math.max(MIN_H, Math.min(sh - y, orig.height + dy));
        }
        if (dir.includes('w')) {
          const maxLeft = orig.x + orig.width - MIN_W;
          const nextX = Math.max(0, Math.min(maxLeft, orig.x + dx));
          width = orig.x + orig.width - nextX;
          x = nextX;
        }
        if (dir.includes('n')) {
          const maxTop = orig.y + orig.height - MIN_H;
          const nextY = Math.max(0, Math.min(maxTop, orig.y + dy));
          height = orig.y + orig.height - nextY;
          y = nextY;
        }

        if (x !== rec.x || y !== rec.y || width !== rec.width || height !== rec.height) {
          resized = true;
          rec.x = x;
          rec.y = y;
          rec.width = width;
          rec.height = height;
          applyRect(rec);
        }
      }

      function onUp(upEvent) {
        if (upEvent.pointerId !== pointerId) return;
        handleEl.removeEventListener('pointermove', onMove);
        handleEl.removeEventListener('pointerup', onUp);
        handleEl.removeEventListener('pointercancel', onUp);
        if (handleEl.hasPointerCapture(pointerId)) {
          handleEl.releasePointerCapture(pointerId);
        }
        if (resized) notifyChange();
      }

      handleEl.addEventListener('pointermove', onMove);
      handleEl.addEventListener('pointerup', onUp);
      handleEl.addEventListener('pointercancel', onUp);
    });
  }

  function createWindowRecord(spec, fromRestore = false) {
    const id = String(spec.id);
    const appId = String(spec.appId || 'notes');
    const title = spec.title || DEFAULT_TITLES[appId] || '窗口';
    let rect;
    if (fromRestore && Number.isFinite(spec.width) && Number.isFinite(spec.height)) {
      const raw = {
        x: Number.isFinite(spec.x) ? Math.max(0, spec.x) : 40,
        y: Number.isFinite(spec.y) ? Math.max(0, spec.y) : 30,
        width: Math.max(MIN_W, spec.width),
        height: Math.max(MIN_H, spec.height)
      };
      rect = isNarrow() ? raw : clampRect(raw);
    } else {
      rect = defaultRect(appId);
    }

    const winEl = makeEl('section', 'fcd-win', {
      role: 'dialog',
      tabindex: '0',
      'data-win-id': id,
      'data-app-id': appId,
      'aria-label': title
    });

    const titleBar = makeEl('header', 'fcd-win-titlebar');
    const iconImg = makeEl('img', 'fcd-win-icon', { src: ICONS[appId] || ICONS.notes, alt: '' });
    const titleSpan = makeEl('span', 'fcd-win-title');
    titleSpan.textContent = title;

    const controls = makeEl('div', 'fcd-win-controls');
    const minBtn = makeEl('button', 'fcd-win-btn fcd-win-btn--min', {
      type: 'button',
      title: '最小化窗口',
      'aria-label': '最小化窗口'
    });
    minBtn.innerHTML = glyphSvg('min');

    const maxBtn = makeEl('button', 'fcd-win-btn fcd-win-btn--max', {
      type: 'button',
      title: '最大化窗口',
      'aria-label': '最大化窗口'
    });
    maxBtn.innerHTML = glyphSvg('max');

    const closeBtn = makeEl('button', 'fcd-win-btn fcd-win-btn--close', {
      type: 'button',
      title: '关闭窗口',
      'aria-label': '关闭窗口'
    });
    closeBtn.innerHTML = glyphSvg('close');

    controls.append(minBtn, maxBtn, closeBtn);
    titleBar.append(iconImg, titleSpan, controls);

    const body = makeEl('div', 'fcd-win-body');
    const grip = makeEl('div', 'fcd-resize-grip', { 'aria-hidden': 'true' });
    winEl.append(titleBar, body, grip);

    const taskBtn = makeEl('button', 'fcd-task-btn', {
      type: 'button',
      title,
      'data-win-id': id,
      'aria-pressed': 'false'
    });
    const taskIcon = makeEl('img', '', { src: ICONS[appId] || ICONS.notes, alt: '' });
    const taskLabel = document.createElement('span');
    taskLabel.textContent = title;
    taskBtn.append(taskIcon, taskLabel);

    const rec = {
      id,
      appId,
      title,
      x: rect.x,
      y: rect.y,
      width: rect.width,
      height: rect.height,
      z: fromRestore && Number.isFinite(spec.z) ? spec.z : ++zCounter,
      minimized: Boolean(fromRestore && spec.minimized),
      maximized: Boolean(fromRestore && spec.maximized),
      restoreRect: fromRestore && spec.restoreRect ? { ...spec.restoreRect } : null,
      closing: false,
      el: winEl,
      body,
      titleEl: titleSpan,
      maxBtn,
      taskBtn,
      taskLabelEl: taskLabel
    };

    for (const dir of RESIZE_DIRS) {
      const handle = makeEl('div', 'fcd-resize fcd-resize--' + dir, { 'aria-hidden': 'true' });
      winEl.append(handle);
      attachResize(rec, handle, dir);
    }

    attachDrag(rec, titleBar);

    titleBar.addEventListener('dblclick', event => {
      if (event.target.closest('.fcd-win-controls')) return;
      toggleMaximizeWindow(id);
    });

    winEl.addEventListener('pointerdown', () => {
      focusWindow(id);
    }, true);

    winEl.addEventListener('focusin', () => {
      if (rec.minimized || (isNarrow() && activeId !== id)) return;
      if (activeId !== id) {
        focusWindow(id, { focusDom: false });
      }
    });

    winEl.addEventListener('keydown', event => {
      if (event.altKey && (event.key === 'm' || event.key === 'M')) {
        event.preventDefault();
        minimizeWindow(id);
        return;
      }
      if (
        !event.ctrlKey &&
        !event.altKey &&
        !event.metaKey &&
        (event.target === winEl || event.target === titleBar) &&
        !rec.maximized &&
        !isNarrow()
      ) {
        const { w: sw, h: sh } = stageSize();
        if (event.shiftKey) {
          const step = 20;
          let dw = 0, dh = 0;
          if (event.key === 'ArrowLeft') dw = -step;
          else if (event.key === 'ArrowRight') dw = step;
          else if (event.key === 'ArrowUp') dh = -step;
          else if (event.key === 'ArrowDown') dh = step;
          if (dw || dh) {
            event.preventDefault();
            const maxW = Math.max(MIN_W, sw - Math.max(0, rec.x));
            const maxH = Math.max(MIN_H, sh - Math.max(0, rec.y));
            const nextW = Math.max(Math.min(MIN_W, sw), Math.min(maxW, rec.width + dw));
            const nextH = Math.max(Math.min(MIN_H, sh), Math.min(maxH, rec.height + dh));
            if (nextW !== rec.width || nextH !== rec.height) {
              rec.width = nextW;
              rec.height = nextH;
              applyRect(rec);
              notifyChange();
            }
          }
        } else {
          const step = 10;
          let dx = 0, dy = 0;
          if (event.key === 'ArrowLeft') dx = -step;
          else if (event.key === 'ArrowRight') dx = step;
          else if (event.key === 'ArrowUp') dy = -step;
          else if (event.key === 'ArrowDown') dy = step;
          if (dx || dy) {
            event.preventDefault();
            const nextX = Math.max(-rec.width + 88, Math.min(sw - 88, rec.x + dx));
            const nextY = Math.max(0, Math.min(Math.max(0, sh - 34), rec.y + dy));
            if (nextX !== rec.x || nextY !== rec.y) {
              rec.x = nextX;
              rec.y = nextY;
              applyRect(rec);
              notifyChange();
            }
          }
        }
      }
    });

    minBtn.addEventListener('click', event => {
      event.stopPropagation();
      minimizeWindow(id);
    });
    maxBtn.addEventListener('click', event => {
      event.stopPropagation();
      toggleMaximizeWindow(id);
    });
    closeBtn.addEventListener('click', event => {
      event.stopPropagation();
      shell.close(id);
    });

    taskBtn.addEventListener('click', () => {
      setStartMenuOpen(false);
      if (rec.id === activeId && !rec.minimized) {
        minimizeWindow(rec.id);
      } else {
        focusWindow(rec.id);
      }
    });

    windows.set(id, rec);
    order.push(id);
    windowsEl.append(winEl);
    taskListEl.append(taskBtn);

    if (rec.maximized && !isNarrow()) applyMaxGeometry(rec);
    else applyRect(rec);

    return rec;
  }

  function updateClock() {
    const now = new Date();
    const hh = String(now.getHours()).padStart(2, '0');
    const mm = String(now.getMinutes()).padStart(2, '0');
    clockEl.textContent = hh + ':' + mm;
    clockEl.dateTime = now.toISOString();
    clockEl.title = now.toLocaleDateString('zh-CN', {
      year: 'numeric',
      month: 'long',
      day: 'numeric',
      weekday: 'long'
    });
  }
  updateClock();
  const clockTimer = setInterval(() => {
    if (!shellEl.isConnected) {
      clearInterval(clockTimer);
      document.removeEventListener('pointerdown', onGlobalPointerDown, true);
      document.removeEventListener('keydown', onGlobalKeyDown);
      window.removeEventListener('resize', updateViewportClass);
      resizeObserver?.disconnect();
      return;
    }
    updateClock();
  }, 1000);

  const resizeObserver = typeof ResizeObserver === 'function'
    ? new ResizeObserver(() => updateViewportClass())
    : null;
  resizeObserver?.observe(shellEl);
  window.addEventListener('resize', updateViewportClass);
  updateViewportClass();

  const shell = {
    open({ id, appId, title }) {
      setStartMenuOpen(false);
      const key = String(id);
      if (windows.has(key)) {
        if (title) shell.title(key, title);
        focusWindow(key);
        return;
      }
      const rec = createWindowRecord({ id: key, appId, title }, false);
      activeId = key;
      syncAllVisualStates();
      onMount?.({ id: rec.id, appId: rec.appId, body: rec.body });
      focusWindowElement(rec);
      notifyChange();
    },

    focus(id) {
      focusWindow(String(id));
    },

    title(id, title) {
      const rec = windows.get(String(id));
      if (!rec) return;
      const next = String(title || '');
      rec.title = next;
      rec.titleEl.textContent = next;
      rec.el.setAttribute('aria-label', next);
      rec.taskLabelEl.textContent = next;
      rec.taskBtn.title = next;
    },

    async close(id) {
      const key = String(id);
      const rec = windows.get(key);
      if (!rec || rec.closing) return false;
      rec.closing = true;
      try {
        const allowed = beforeClose ? await beforeClose(key) : true;
        if (allowed === false) {
          rec.closing = false;
          return false;
        }
      } catch (error) {
        rec.closing = false;
        throw error;
      }

      rec.el.remove();
      rec.taskBtn.remove();
      windows.delete(key);
      const idx = order.indexOf(key);
      if (idx >= 0) order.splice(idx, 1);

      if (activeId === key) {
        activeId = topVisibleId();
      }
      syncAllVisualStates();
      if (activeId) focusWindowElement(windows.get(activeId));
      onClose?.(key);
      notifyChange();
      return true;
    },

    snapshot() {
      return {
        version: 1,
        activeId,
        windows: order.map(id => {
          const rec = windows.get(id);
          return {
            id: rec.id,
            appId: rec.appId,
            title: rec.title,
            x: Math.round(rec.x),
            y: Math.round(rec.y),
            width: Math.round(rec.width),
            height: Math.round(rec.height),
            z: rec.z,
            minimized: rec.minimized,
            maximized: rec.maximized,
            restoreRect: rec.restoreRect ? { ...rec.restoreRect } : null
          };
        })
      };
    },

    restore(snapshot) {
      for (const rec of windows.values()) {
        rec.el.remove();
        rec.taskBtn.remove();
      }
      windows.clear();
      order.length = 0;
      activeId = null;

      if (!snapshot || !Array.isArray(snapshot.windows)) return;

      let maxZ = 20;
      const seen = new Set();
      for (const item of snapshot.windows) {
        if (!item || !item.id || seen.has(String(item.id))) continue;
        seen.add(String(item.id));
        const rec = createWindowRecord(item, true);
        if (rec.z > maxZ) maxZ = rec.z;
        onMount?.({ id: rec.id, appId: rec.appId, body: rec.body });
      }
      zCounter = maxZ;

      const preferred = snapshot.activeId && windows.get(String(snapshot.activeId));
      if (preferred && !preferred.minimized) {
        activeId = preferred.id;
      } else {
        activeId = topVisibleId();
      }
      syncAllVisualStates();
      if (activeId) focusWindowElement(windows.get(activeId));
    }
  };

  return shell;
}
