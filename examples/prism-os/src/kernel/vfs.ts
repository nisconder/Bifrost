import { LIGHTING_PRESETS, type LightingPresetId, type StudioModelId, type VFSFileExt, type VFSNode, type VFSNodeType } from '@/contracts';

export const HOME_PATH = '/home/prism';
export const VFS_STORAGE_KEY = 'prism-os.vfs.v1';
export type NodeMap = Record<string, VFSNode>;
export type VFSStorage = Pick<Storage, 'getItem' | 'setItem'>;

const seedTimestamp = '2026-01-01T00:00:00.000Z';
const presetModels: Record<LightingPresetId, StudioModelId> = {
  astral: 'astrolabe', solar: 'helios', nebula: 'vessel', obsidian: 'reactor',
};
const seedPresets = Object.values(LIGHTING_PRESETS).map(preset => {
  const lighting = { preset: preset.id, bloomIntensity: preset.defaultBloom, prismDispersion: preset.defaultDispersion,
    chromaticAberration: preset.defaultChromatic, volumetricDensity: preset.defaultVolumetric };
  return {
    path: HOME_PATH + '/presets/' + preset.id + '.prism',
    legacyContent: JSON.stringify(lighting, null, 2),
    content: JSON.stringify({ ...lighting, studioModel: presetModels[preset.id] }, null, 2),
  };
});

export function resolvePath(input: string, cwd = HOME_PATH): string {
  let path = input;
  if (path === '~' || path.startsWith('~/')) path = HOME_PATH + path.slice(1);
  if (!path.startsWith('/')) path = cwd + '/' + path;
  const parts: string[] = [];
  for (const part of path.split('/')) {
    if (part === '..') parts.pop();
    else if (part && part !== '.') parts.push(part);
  }
  return '/' + parts.join('/');
}

export function parentPath(path: string) { return path.slice(0, path.lastIndexOf('/')) || '/'; }
export function basename(path: string) { return path.slice(path.lastIndexOf('/') + 1) || '/'; }

function fileExt(name: string): VFSFileExt | undefined {
  const ext = name.includes('.') ? name.split('.').pop()?.toLowerCase() : undefined;
  return ext === 'prism' || ext === 'glsl' || ext === 'md' || ext === 'json' || ext === 'txt' ? ext : undefined;
}

function makeNode(path: string, type: VFSNodeType, content = '', timestamp = new Date().toISOString()): VFSNode {
  const name = basename(path);
  const base = { id: path, name, path, type, updatedAt: timestamp };
  return type === 'folder' ? { ...base, children: [] } : { ...base, ext: fileExt(name), content };
}

export function createSeedVFS(): NodeMap {
  const nodes: NodeMap = {};
  function add(path: string, type: VFSNodeType, content?: string) {
    nodes[path] = makeNode(path, type, content, seedTimestamp);
    if (path !== '/') nodes[parentPath(path)].children!.push(path);
  }
  for (const path of ['/', '/home', HOME_PATH, HOME_PATH + '/presets', HOME_PATH + '/shaders', HOME_PATH + '/docs']) add(path, 'folder');
  for (const preset of seedPresets) add(preset.path, 'file', preset.content);
  add(HOME_PATH + '/shaders/caustics.glsl', 'file',
    '// Caustic study · phase intersections in the resonator plane\nfloat caustic(vec2 uv, float t) {\n  vec2 wave = sin(uv * 12.0 + vec2(t, -t));\n  return pow(1.0 - abs(wave.x * wave.y), 9.0);\n}\n');
  add(HOME_PATH + '/shaders/dispersion.glsl', 'file',
    '// Refraction study · channel-specific indices of refraction\nvec3 redRay(vec3 ray, vec3 normal) {\n  return refract(ray, normal, 1.0 / 1.514);\n}\n');
  add(HOME_PATH + '/docs/field-guide.md', 'file',
    '# 光场操作手册\n\n在 presets 中双击 .prism 文件即可应用光效。在 shaders 中可以预览 GLSL 笔记。\n\n## 终端示例\n\ntheme solar\nbloom 1.25\ncamera orbit\ncat ~/shaders/caustics.glsl\n\nCtrl + K 打开全局检索。');
  return nodes;
}

export function listDirectory(nodes: NodeMap, path: string): VFSNode[] {
  return (nodes[path]?.children ?? []).map(key => nodes[key]).sort((a, b) =>
    Number(b.type === 'folder') - Number(a.type === 'folder') || a.name.localeCompare(b.name));
}

export type VFSEdit = { nodes: NodeMap; path: string } | { error: string };

export function createNode(nodes: NodeMap, parent: string, name: string, type: VFSNodeType, content?: string): VFSEdit {
  if (nodes[parent]?.type !== 'folder') return { error: 'Folder not found: ' + parent };
  if (!name.trim() || /[/\\\u0000-\u001f]/.test(name) || name === '.' || name === '..') return { error: 'Invalid file name' };
  const path = (parent === '/' ? '' : parent) + '/' + name;
  if (nodes[path]) return { error: 'Already exists: ' + path };
  const node = makeNode(path, type, content);
  return { nodes: { ...nodes, [path]: node,
    [parent]: { ...nodes[parent], updatedAt: node.updatedAt, children: [...nodes[parent].children!, path] } }, path };
}

export function updateFile(nodes: NodeMap, path: string, content: string): VFSEdit {
  if (nodes[path]?.type !== 'file') return { error: 'File not found: ' + path };
  return { nodes: { ...nodes, [path]: { ...nodes[path], content, updatedAt: new Date().toISOString() } }, path };
}

export function deleteNode(nodes: NodeMap, path: string): VFSEdit {
  if (!nodes[path]) return { error: 'Path not found: ' + path };
  if (path === '/' || path === '/home' || path === HOME_PATH) return { error: 'System folder: ' + path };
  const parent = parentPath(path);
  const next = { ...nodes };
  for (const key of Object.keys(next)) {
    if (key === path || key.startsWith(path + '/')) delete next[key];
  }
  next[parent] = { ...next[parent], updatedAt: new Date().toISOString(),
    children: next[parent].children!.filter(child => child !== path) };
  return { nodes: next, path };
}

export function browserStorage(): VFSStorage | null {
  try { return typeof window === 'undefined' ? null : window.localStorage; }
  catch { return null; }
}

export function decodeVFS(raw: string | null): NodeMap {
  try {
    if (!raw) return createSeedVFS();
    const saved = JSON.parse(raw);
    if (saved.version !== 1 || !Array.isArray(saved.entries)) return createSeedVFS();
    const nodes: NodeMap = {};
    // Rebuild parent indexes from canonical paths to avoid dangling links on reload.
    for (const { path, type, content, updatedAt } of saved.entries) {
      if (typeof path !== 'string' || !path.startsWith('/') || path !== resolvePath(path) || nodes[path]
        || !['file', 'folder'].includes(type) || (type === 'file' && typeof content !== 'string')
        || typeof updatedAt !== 'string') return createSeedVFS();
      nodes[path] = makeNode(path, type, content, updatedAt);
    }
    if (nodes[HOME_PATH]?.type !== 'folder' || nodes['/']?.type !== 'folder') return createSeedVFS();
    for (const node of Object.values(nodes)) {
      if (node.path === '/') continue;
      const parent = nodes[parentPath(node.path)];
      if (parent?.type !== 'folder') return createSeedVFS();
      parent.children!.push(node.path);
    }
    // Existing desktops receive the new model only on untouched, originally shipped files.
    for (const preset of seedPresets) {
      const node = nodes[preset.path];
      if (node?.updatedAt === seedTimestamp && node.content === preset.legacyContent) node.content = preset.content;
    }
    return nodes;
  } catch { return createSeedVFS(); }
}

export function loadVFS(storage: VFSStorage | null): NodeMap {
  try { return decodeVFS(storage?.getItem(VFS_STORAGE_KEY) ?? null); }
  catch { return createSeedVFS(); }
}

export function saveVFS(storage: VFSStorage | null, nodes: NodeMap) {
  storage?.setItem(VFS_STORAGE_KEY, JSON.stringify({ version: 1, entries: Object.values(nodes) }));
}
