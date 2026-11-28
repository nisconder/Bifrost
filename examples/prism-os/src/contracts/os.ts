export type AppId =
  | 'studio3d'
  | 'lighting'
  | 'sonic'
  | 'terminal'
  | 'files'
  | 'monitor'
  | 'about';

export type SnapZone = 'none' | 'left' | 'right' | 'maximize';
export type WorkspaceId = 1 | 2 | 3;
export type VFSNodeType = 'folder' | 'file';
export type VFSFileExt = 'prism' | 'glsl' | 'md' | 'json' | 'txt';
export type NotificationTone = 'info' | 'prism' | 'amber' | 'error';

export interface WindowRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface ViewportSize {
  width: number;
  height: number;
}

export interface WindowState {
  id: string;
  appId: AppId;
  title: string;
  workspace: WorkspaceId;
  rect: WindowRect;
  restoreRect?: WindowRect;
  zIndex: number;
  minimized: boolean;
  maximized: boolean;
  snapZone: SnapZone;
  accentColor: string;
}

export interface AppManifest {
  id: AppId;
  title: string;
  shortTitle: string;
  icon: string;
  accentColor: string;
  defaultSize: { width: number; height: number };
  minSize: { width: number; height: number };
  pinToDock: boolean;
  description: string;
}

export interface AppWindowProps {
  windowId: string;
  isFocused: boolean;
}

export interface VFSNode {
  id: string;
  name: string;
  path: string;
  type: VFSNodeType;
  ext?: VFSFileExt;
  content?: string;
  updatedAt: string;
  children?: string[];
}

export interface NotificationItem {
  id: string;
  title: string;
  body: string;
  tone: NotificationTone;
  createdAt: number;
}

export interface VFSOperationResult {
  ok: boolean;
  path?: string;
  error?: string;
}

export interface OSStoreState {
  booted: boolean;
  activeWorkspace: WorkspaceId;
  missionControlOpen: boolean;
  spotlightOpen: boolean;
  windows: WindowState[];
  focusedWindowId: string | null;
  nextZIndex: number;
  notifications: NotificationItem[];
  vfsNodes: Record<string, VFSNode>;
  currentCwd: string;

  setBooted: (booted: boolean) => void;
  setWorkspace: (workspace: WorkspaceId) => void;
  setMissionControl: (open: boolean) => void;
  toggleMissionControl: () => void;
  setSpotlight: (open: boolean) => void;
  toggleSpotlight: () => void;

  openApp: (
    appId: AppId,
    options?: { workspace?: WorkspaceId; title?: string; viewport?: ViewportSize },
  ) => string;
  closeWindow: (id: string) => void;
  focusWindow: (id: string) => void;
  moveWindow: (id: string, x: number, y: number, viewport?: ViewportSize) => void;
  resizeWindow: (id: string, rect: WindowRect, viewport?: ViewportSize) => void;
  toggleMinimize: (id: string) => void;
  restoreWindow: (id: string) => void;
  toggleMaximize: (id: string, viewport?: ViewportSize) => void;
  snapWindow: (id: string, zone: SnapZone, viewport?: ViewportSize) => void;

  pushNotification: (item: Omit<NotificationItem, 'id' | 'createdAt'>) => string;
  dismissNotification: (id: string) => void;

  setCwd: (path: string) => void;
  createVFSNode: (
    parentPath: string,
    name: string,
    type: VFSNodeType,
    content?: string,
  ) => VFSOperationResult;
  updateVFSFile: (path: string, content: string) => VFSOperationResult;
  deleteVFSNode: (path: string) => VFSOperationResult;
  getVFSNode: (path: string) => VFSNode | undefined;
  listVFSDirectory: (path: string) => VFSNode[];
  resetDemoDesktop: (viewport?: ViewportSize) => void;
}

export const APP_MANIFESTS: Record<AppId, AppManifest> = {
  studio3d: {
    id: 'studio3d',
    title: '3D 光学雕塑工坊',
    shortTitle: '3D 工坊',
    icon: 'Box',
    accentColor: '#5CE1E6',
    defaultSize: { width: 760, height: 520 },
    minSize: { width: 520, height: 380 },
    pinToDock: true,
    description: '检视 4 座高精度程序化 3D 雕塑，支持爆炸拆解视图与物理材质切换。',
  },
  lighting: {
    id: 'lighting',
    title: '光效与着色器中控台',
    shortTitle: '光效中控',
    icon: 'Sparkles',
    accentColor: '#FFB86C',
    defaultSize: { width: 460, height: 540 },
    minSize: { width: 380, height: 420 },
    pinToDock: true,
    description: '实时调控 HDR Bloom、色散、体积光束密度、棱镜折射与相机机位。',
  },
  sonic: {
    id: 'sonic',
    title: '声光谐振合成器',
    shortTitle: '声光频谱',
    icon: 'AudioLines',
    accentColor: '#A78BFA',
    defaultSize: { width: 520, height: 420 },
    minSize: { width: 420, height: 340 },
    pinToDock: true,
    description: 'Web Audio 程序化环境音合成器，实时 FFT 驱动桌面 3D 棱镜星盘律动。',
  },
  terminal: {
    id: 'terminal',
    title: 'Prism 光学终端',
    shortTitle: '终端',
    icon: 'Terminal',
    accentColor: '#5CE1E6',
    defaultSize: { width: 640, height: 430 },
    minSize: { width: 420, height: 300 },
    pinToDock: true,
    description: '连接虚拟文件系统与 3D 渲染管线的交互式命令行（theme / bloom / camera / ls）。',
  },
  files: {
    id: 'files',
    title: '空间文件管理器',
    shortTitle: '文件',
    icon: 'FolderOpen',
    accentColor: '#FFB86C',
    defaultSize: { width: 680, height: 460 },
    minSize: { width: 480, height: 340 },
    pinToDock: true,
    description: '浏览虚拟文件系统，预览 GLSL 与文档，双击 .prism 预设文件即时改变光效。',
  },
  monitor: {
    id: 'monitor',
    title: '系统遥测监视器',
    shortTitle: '遥测',
    icon: 'Activity',
    accentColor: '#34D399',
    defaultSize: { width: 560, height: 440 },
    minSize: { width: 420, height: 340 },
    pinToDock: true,
    description: '监控实时渲染帧率、Draw Calls、三角面数与活动窗口进程。',
  },
  about: {
    id: 'about',
    title: '关于 PRISM OS',
    shortTitle: '关于',
    icon: 'Compass',
    accentColor: '#EBF4FF',
    defaultSize: { width: 460, height: 360 },
    minSize: { width: 380, height: 300 },
    pinToDock: false,
    description: 'PRISM OS 光学琉璃空间操作系统架构、快捷键与协同构建信息。',
  },
};

export const APP_LIST: AppManifest[] = Object.values(APP_MANIFESTS);
