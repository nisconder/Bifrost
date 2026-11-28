import { APP_MANIFESTS, LIGHTING_PRESETS, STUDIO_MODELS, type AppId, type LightingPresetId, type OSStoreState,
  type QualityLevel, type SceneStoreState, type VFSOperationResult, type WorkspaceId } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';
import { CAMERA_PRESETS, LIGHTING_LIMITS } from '@/store/sceneStore';
import { basename, HOME_PATH, parentPath, resolvePath } from './vfs';

export const COMMANDS = {
  help: 'help [command]', clear: 'clear', history: 'history', echo: 'echo <text>',
  pwd: 'pwd', cd: 'cd [folder]', ls: 'ls [folder]', cat: 'cat <file>', mkdir: 'mkdir <folder>',
  touch: 'touch <file>', write: 'write <file> <text>', rm: 'rm <path>', apply: 'apply <file.prism>',
  open: 'open <app|path>', theme: 'theme [astral|solar|nebula|obsidian]', bloom: 'bloom [0–2.2]',
  camera: 'camera [boot|desktop|mission|studio|orbit]', quality: 'quality [ultra|balanced|eco]',
  model: 'model [astrolabe|helios|vessel|reactor]',
  pulse: 'pulse [intensity]', workspace: 'workspace [1|2|3]', mission: 'mission', ps: 'ps',
} as const;

export interface CommandResult { ok: boolean; output: string; clear?: boolean }
const success = (output = ''): CommandResult => ({ ok: true, output });
const failure = (output: string): CommandResult => ({ ok: false, output });

function tokenize(input: string, partial = false) {
  const words: { text: string; start: number }[] = [];
  let quote = '', text = '', start = -1, escaped = false;
  for (let i = 0; i < input.length; i++) {
    const c = input[i];
    if (!quote && !escaped && /\s/.test(c)) {
      if (start !== -1) words.push({ text, start });
      start = -1; text = '';
      continue;
    }
    if (start === -1) start = i;
    if (escaped) { text += c; escaped = false; }
    else if (c === '\\' && quote !== "'") escaped = true;
    else if (quote) { if (c === quote) quote = ''; else text += c; }
    else if (c === "'" || c === '"') quote = c;
    else text += c;
  }
  if (!partial && (escaped || quote)) throw Error('Unclosed quote or escape');
  if (start !== -1) words.push({ text, start });
  else if (partial) words.push({ text: '', start: input.length });
  return words;
}

function operation(result: VFSOperationResult) {
  return result.ok ? success(result.path) : failure(result.error ?? 'Operation failed');
}

export function executeCommand(input: string, os: OSStoreState = useOSStore.getState(),
  scene: SceneStoreState = useSceneStore.getState(), history: readonly string[] = []): CommandResult {
  let words: string[];
  try { words = tokenize(input).map(token => token.text); }
  catch (e) { return failure((e as Error).message); }
  if (!words.length) return success();
  const [command, ...args] = words;
  if (!Object.hasOwn(COMMANDS, command)) return failure('Unknown command: ' + command + '. Try help.');
  const name = command as keyof typeof COMMANDS;
  const arg = args[0];
  const target = resolvePath(arg ?? '', os.currentCwd);
  const usage = () => failure('Usage: ' + COMMANDS[name]);
  if (args.length > 1 && name !== 'write' && name !== 'echo') return usage();
  const node = os.getVFSNode(target);
  function readPreset() {
    if (node?.type !== 'file' || node.ext !== 'prism') return failure('Expected a .prism file: ' + target);
    const result = scene.applyPrismFileContent(node.content ?? '');
    return result.ok ? success('Applied ' + (result.appliedPreset ?? node.name)) : failure(result.error ?? 'Invalid preset');
  }
  switch (name) {
    case 'help':
      if (arg === undefined) return success(Object.values(COMMANDS).join('\n'));
      return Object.hasOwn(COMMANDS, arg) ? success(COMMANDS[arg as keyof typeof COMMANDS]) : failure('Unknown command: ' + arg);
    case 'clear': return arg === undefined ? { ...success(), clear: true } : usage();
    case 'history': return arg === undefined ? success(history.map((line, i) => String(i + 1).padStart(3) + '  ' + line).join('\n')) : usage();
    case 'echo': return success(args.join(' '));
    case 'pwd': return arg === undefined ? success(os.currentCwd) : usage();
    case 'cd': {
      const dest = arg === undefined ? HOME_PATH : target;
      if (os.getVFSNode(dest)?.type !== 'folder') return failure('Folder not found: ' + dest);
      os.setCwd(dest); return success(dest);
    }
    case 'ls':
      if (node?.type !== 'folder') return failure('Folder not found: ' + target);
      return success(os.listVFSDirectory(target).map(n => n.name + (n.type === 'folder' ? '/' : '')).join('\n'));
    case 'cat': return node?.type === 'file' ? success(node.content) : failure('File not found: ' + target);
    case 'mkdir': case 'touch': case 'write': {
      if (!arg || (name === 'write' && args.length < 2)) return usage();
      const text = args.slice(1).join(' ');
      if (name === 'write' && node) return operation(os.updateVFSFile(target, text));
      if (name === 'touch' && node?.type === 'file') return operation(os.updateVFSFile(target, node.content ?? ''));
      return operation(os.createVFSNode(parentPath(target), basename(target), name === 'mkdir' ? 'folder' : 'file', text));
    }
    case 'rm': return arg ? operation(os.deleteVFSNode(target)) : usage();
    case 'apply': return arg ? readPreset() : usage();
    case 'open':
      if (!arg) return usage();
      if (Object.hasOwn(APP_MANIFESTS, arg)) { os.openApp(arg as AppId); return success('Opened ' + arg); }
      if (!node) return failure('Path not found: ' + target);
      if (node.type === 'folder') { os.setCwd(target); os.openApp('files'); return success(target); }
      return node.ext === 'prism' ? readPreset() : success(node.content);
    case 'theme':
      if (arg === undefined) return success(scene.lighting.preset);
      if (!Object.hasOwn(LIGHTING_PRESETS, arg)) return usage();
      scene.applyPreset(arg as LightingPresetId); return success(arg);
    case 'bloom': {
      if (arg === undefined) return success(String(scene.lighting.bloomIntensity));
      const v = Number(arg);
      if (!arg.trim() || !Number.isFinite(v) || v < 0 || v > LIGHTING_LIMITS.bloomIntensity) return usage();
      scene.updateLighting({ bloomIntensity: v }); return success(String(v));
    }
    case 'camera': {
      if (arg === undefined) return success(scene.lighting.cameraPreset);
      const id = CAMERA_PRESETS.find(cam => cam === arg);
      if (!id) return usage();
      scene.setCameraPreset(id); return success(id);
    }
    case 'model': {
      if (arg === undefined) return success(scene.studio.activeModel);
      const model = Object.values(STUDIO_MODELS).find(m => m.id === arg);
      if (!model) return usage();
      scene.setStudioModel(model.id); return success(model.id);
    }
    case 'quality':
      if (arg === undefined) return success(scene.lighting.quality);
      if (!['ultra', 'balanced', 'eco'].includes(arg)) return usage();
      scene.setQuality(arg as QualityLevel); return success(arg);
    case 'pulse': {
      const intensity = arg === undefined ? 1 : Number(arg);
      if (arg === '' || !Number.isFinite(intensity) || intensity < 0) return usage();
      scene.triggerPulse(intensity); return success('Pulse ×' + intensity);
    }
    case 'workspace':
      if (arg === undefined) return success(String(os.activeWorkspace));
      if (!['1', '2', '3'].includes(arg)) return usage();
      os.setWorkspace(Number(arg) as WorkspaceId); return success(arg);
    case 'mission':
      if (arg !== undefined) return usage();
      os.toggleMissionControl(); return success(os.missionControlOpen ? 'Desktop' : 'Mission Control');
    case 'ps': return arg === undefined ? success(os.windows.map(w => 'WS' + w.workspace + '  ' + w.appId + '  ' + w.title).join('\n')) : usage();
  }
}

export function completeCommand(input: string, os: OSStoreState = useOSStore.getState()) {
  const tokens = tokenize(input, true), token = tokens[tokens.length - 1], command = tokens[0].text;
  const enums: Record<string, readonly string[]> = {
    help: Object.keys(COMMANDS), theme: Object.keys(LIGHTING_PRESETS), camera: CAMERA_PRESETS,
    quality: ['ultra', 'balanced', 'eco'], workspace: ['1', '2', '3'], model: Object.keys(STUDIO_MODELS),
  };
  let candidates: readonly string[] = [];
  if (tokens.length === 1) candidates = Object.keys(COMMANDS);
  else if (tokens.length === 2 && Object.hasOwn(enums, command)) candidates = enums[command];
  else if (tokens.length === 2 && ['ls','cd','cat','apply','open','write','touch','mkdir','rm'].includes(command)) {
    const prefix = token.text.slice(0, token.text.lastIndexOf('/') + 1);
    const entries = os.listVFSDirectory(prefix || '.').filter(n =>
      (command !== 'cd' && command !== 'ls' || n.type === 'folder') &&
      (command !== 'apply' || n.type === 'folder' || n.ext === 'prism'));
    candidates = entries.map(n => prefix + n.name + (n.type === 'folder' ? '/' : ''));
    if (command === 'open' && !prefix) candidates = [...Object.keys(APP_MANIFESTS), ...candidates];
    if (token.text === '~') candidates = ['~/'];
  }
  const options = candidates.filter(v => v.startsWith(token.text)).sort();
  if (!options.length) return { input, options };
  let common = options[0];
  for (const word of options) while (!word.startsWith(common)) common = common.slice(0, -1);
  const end = options.length === 1 && !common.endsWith('/') ? ' ' : '';
  return { input: input.slice(0, token.start) + common.replace(/[\s\\'"]/g, c => '\\' + c) + end, options };
}
