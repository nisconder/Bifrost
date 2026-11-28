import { VIEWPORT_SAFE_AREA, type AppManifest, type SnapZone, type ViewportSize, type WindowRect } from '@/contracts';

function viewportSize(): ViewportSize {
  return typeof window === 'undefined'
    ? { width: 1440, height: 900 }
    : { width: window.innerWidth, height: window.innerHeight };
}

function limit(value: number, min: number, max: number) {
  return Math.min(max, Math.max(min, Number.isFinite(value) ? value : min));
}

export function desktopBounds(viewport = viewportSize()): WindowRect {
  const { edgeMargin, topBarHeight, dockReservedHeight } = VIEWPORT_SAFE_AREA;
  const w = Math.max(1, Math.floor(viewport.width) || 1);
  const h = Math.max(1, Math.floor(viewport.height) || 1);
  const x = Math.min(edgeMargin, Math.floor((w - 1) / 2));
  const y = Math.min(topBarHeight + edgeMargin, Math.floor((h - 1) / 2));
  const bottom = Math.min(dockReservedHeight + edgeMargin, Math.floor((h - 1) / 2));
  return { x, y, width: w - x * 2, height: h - y - bottom };
}

export function clampWindow(rect: WindowRect, minSize: ViewportSize, viewport?: ViewportSize): WindowRect {
  const area = desktopBounds(viewport);
  const width = limit(rect.width, Math.min(area.width, minSize.width), area.width);
  const height = limit(rect.height, Math.min(area.height, minSize.height), area.height);
  return {
    x: limit(rect.x, area.x, area.x + area.width - width),
    y: limit(rect.y, area.y, area.y + area.height - height),
    width, height,
  };
}

export function snapRect(zone: Exclude<SnapZone, 'none'>, viewport?: ViewportSize): WindowRect {
  const area = desktopBounds(viewport);
  if (zone === 'maximize' || area.width < 3) return area;
  const gap = Math.min(VIEWPORT_SAFE_AREA.edgeMargin, area.width - 2);
  const left = Math.floor((area.width - gap) / 2);
  return zone === 'left'
    ? { ...area, width: left }
    : { ...area, x: area.x + left + gap, width: area.width - gap - left };
}

export function initialRect(app: AppManifest, count: number, viewport?: ViewportSize): WindowRect {
  const area = desktopBounds(viewport);
  const cascade = 22 * (count % 6);
  return clampWindow({
    x: area.x + 20 + cascade, y: area.y + 16 + cascade, ...app.defaultSize,
  }, app.minSize, viewport);
}
