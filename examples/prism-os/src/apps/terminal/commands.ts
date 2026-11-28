import { APP_MANIFESTS, type AppId, type OSStoreState, type SceneStoreState } from '@/contracts';
import { COMMANDS, completeCommand, executeCommand, type CommandResult } from '@/kernel';
import { useOSStore, useSceneStore } from '@/store';

const extra = { tree: 'tree [folder]', neofetch: 'neofetch', launch: 'launch <app>' };
export const terminalCommands = { ...COMMANDS, ...extra };

function tree(os: OSStoreState, folder: string) {
  const lines = [folder];
  function visit(path: string, prefix: string) {
    const entries = os.listVFSDirectory(path);
    entries.forEach((n,i) => {
      const last = i === entries.length - 1;
      lines.push(prefix + (last ? '└── ' : '├── ') + n.name + (n.type === 'folder' ? '/' : ''));
      if (n.type === 'folder') visit(n.path, prefix + (last ? '    ' : '│   '));
    });
  }
  visit(folder, '');
  return lines.join('\n');
}

export function runTerminalLine(input: string, os: OSStoreState = useOSStore.getState(),
  scene: SceneStoreState = useSceneStore.getState(), history: readonly string[] = []): CommandResult {
  const [, name = '', tail = ''] = input.match(/^\s*(\S+)([\s\S]*)$/) ?? [];
  const arg = tail.trim();
  if (name === 'tree') {
    if (!arg) return { ok: true, output: tree(os, os.currentCwd) };
    // Reuse the kernel's quoting and directory validation without changing the working folder.
    const target = executeCommand('cd' + tail, { ...os, setCwd: () => {} }, scene);
    return target.ok ? { ok: true, output: tree(os, target.output) } : target;
  }
  if (name === 'neofetch') {
    if (arg) return { ok: false, output: 'Usage: neofetch' };
    return { ok: true, output: ['PRISM OS 1.0', 'Workspace  ' + os.activeWorkspace + ' / 3',
      'Windows    ' + os.windows.length, 'Lighting   ' + scene.lighting.preset,
      'Camera     ' + scene.lighting.cameraPreset, 'Quality    ' + scene.lighting.quality,
      'Directory  ' + os.currentCwd].join('\n') };
  }
  if (name === 'launch') {
    if (!Object.hasOwn(APP_MANIFESTS, arg)) return { ok: false, output: 'Usage: launch ' + Object.keys(APP_MANIFESTS).join('|') };
    os.openApp(arg as AppId);
    return { ok: true, output: 'Opened ' + APP_MANIFESTS[arg as AppId].title };
  }
  if (name === 'help' && !arg) return { ok: true, output: Object.values(terminalCommands).join('\n') };
  if (name === 'help' && Object.hasOwn(extra, arg)) return { ok: true, output: extra[arg as keyof typeof extra] };
  return executeCommand(input, os, scene, history);
}

export function completeTerminalLine(input: string) {
  const simple = input.match(/^(\s*)(\S*)$/);
  const args = input.match(/^(\s*)(help|launch|tree)(\s+)([\s\S]*)$/);
  if (args?.[2] === 'tree') {
    const core = completeCommand('cd' + args[3] + args[4]);
    return { input: args[1] + 'tree' + core.input.slice(2), options: core.options };
  }
  if (!simple && !args) return completeCommand(input);
  const prefix = simple ? simple[1] : args![1] + args![2] + args![3];
  const word = simple ? simple[2] : args![4];
  const names = args?.[2] === 'launch' ? Object.keys(APP_MANIFESTS) : Object.keys(terminalCommands);
  const options = names.filter(v => v.startsWith(word)).sort();
  if (!options.length) return { input, options };
  let common = options[0];
  for (const option of options) while (!option.startsWith(common)) common = common.slice(0, -1);
  return { input: prefix + common + (options.length === 1 ? ' ' : ''), options };
}
