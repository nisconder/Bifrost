export const PRISM_COLORS = {
  voidObsidian: '#070A12',
  midnightSlate: '#0E1525',
  opticalIce: '#EBF4FF',
  prismCyan: '#5CE1E6',
  causticAmber: '#FFB86C',
  dichroicViolet: '#A78BFA',
} as const;

export const Z_LAYERS = {
  canvas: 0,
  desktopWidgets: 5,
  windows: 10,
  missionControl: 45,
  dock: 60,
  topBar: 70,
  spotlight: 85,
  notifications: 90,
  boot: 100,
} as const;

export const VIEWPORT_SAFE_AREA = {
  topBarHeight: 42,
  dockReservedHeight: 92,
  edgeMargin: 12,
} as const;

export const SPRING_PRESETS = {
  window: { type: 'spring' as const, stiffness: 360, damping: 32, mass: 0.85 },
  dock: { type: 'spring' as const, stiffness: 420, damping: 28, mass: 0.6 },
  mission: { type: 'spring' as const, stiffness: 260, damping: 28, mass: 0.9 },
  boot: { type: 'spring' as const, stiffness: 180, damping: 24, mass: 1.0 },
  subtle: { type: 'spring' as const, stiffness: 320, damping: 30, mass: 0.7 },
};
