import { act, type ReactNode } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { useOSStore, useSceneStore } from '@/store';
import { TerminalApp } from '../terminal/TerminalApp';
import { runTerminalLine } from '../terminal/commands';
import { FileExplorerApp } from '../files/FileExplorerApp';
import { SystemMonitorApp } from '../monitor/SystemMonitorApp';
import { CommandSpotlight } from '@/components/spotlight/CommandSpotlight';

let container: HTMLDivElement, root: Root;
beforeEach(() => {
  Object.assign(globalThis,{ IS_REACT_ACT_ENVIRONMENT: true });
  localStorage.clear();
  useOSStore.setState(useOSStore.getInitialState(),true);
  useSceneStore.setState(useSceneStore.getInitialState(),true);
  container = document.createElement('div'); document.body.append(container); root = createRoot(container);
});
afterEach(() => { act(() => root.unmount()); container.remove(); });

function render(element: ReactNode) { act(() => root.render(element)); }
function type(input: HTMLInputElement, value: string) {
  act(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value')!.set!.call(input,value);
    input.dispatchEvent(new Event('input',{ bubbles: true }));
  });
}
function key(element: EventTarget, value: string, options: KeyboardEventInit = {}) {
  act(() => { element.dispatchEvent(new KeyboardEvent('keydown',{ key: value,bubbles: true,cancelable: true,...options })); });
}
function click(element: Element, double = false) {
  act(() => { element.dispatchEvent(new MouseEvent(double ? 'dblclick' : 'click',{ bubbles: true,cancelable: true })); });
}
function named(name: string) { return container.querySelector('[aria-label="' + name + '"]')!; }
function currentWindow() { return useOSStore.getState().windows.at(-1)!; }

describe('Prism Terminal', () => {
  it('connects the required filesystem, system and lighting commands', () => {
    const run = (line: string) => runTerminalLine(line);
    expect(run('ls').output).toContain('presets/');
    expect(run('mkdir "work log"').ok).toBe(true);
    expect(run('cd "work log"').ok).toBe(true);
    expect(run('touch sample.txt').ok).toBe(true);
    expect(run('write sample.txt hello').ok).toBe(true);
    expect(run('cat sample.txt').output).toBe('hello');
    expect(run('tree ~').output).toContain('sample.txt');
    expect(useOSStore.getState().currentCwd).toBe('/home/prism/work log');
    expect(run('rm sample.txt').ok).toBe(true); expect(run('ls').output).toBe('');
    expect(run('neofetch').output).toContain('PRISM OS');
    expect(run('theme solar').ok).toBe(true); expect(run('bloom 1.3').ok).toBe(true); expect(run('camera orbit').ok).toBe(true);
    expect(useSceneStore.getState().lighting).toMatchObject({ preset: 'solar', bloomIntensity: 1.3, cameraPreset: 'orbit' });
    expect(run('launch monitor').ok).toBe(true); expect(currentWindow().appId).toBe('monitor');
    expect(run('clear').clear).toBe(true); expect(run('help').output).toContain('tree [folder]');
    expect(run('launch unknown').ok).toBe(false);
  });
  it('executes from the input and restores both command history and the unfinished draft', () => {
    const id = useOSStore.getState().openApp('terminal');
    render(<TerminalApp windowId={id} isFocused/>);
    const input = named('终端命令') as HTMLInputElement;
    type(input,'theme n'); key(input,'Tab'); expect(input.value).toBe('theme nebula ');
    act(() => { input.form!.dispatchEvent(new Event('submit',{ bubbles: true,cancelable: true })); });
    expect(useSceneStore.getState().lighting.preset).toBe('nebula'); expect(named('命令记录').textContent).toContain('nebula');
    type(input,'unfinished'); key(input,'ArrowUp'); expect(input.value).toBe('theme nebula ');
    key(input,'ArrowDown'); expect(input.value).toBe('unfinished');
    render(null); render(<TerminalApp windowId={id} isFocused/>);
    expect(named('命令记录').textContent).toContain('theme nebula');
  });

  it('discovers the model command and completes a model name from the live input', () => {
    const id = useOSStore.getState().openApp('terminal');
    render(<TerminalApp windowId={id} isFocused/>);
    const input = named('终端命令') as HTMLInputElement;
    expect(runTerminalLine('help').output).toContain('model [astrolabe|helios|vessel|reactor]');
    type(input, 'mod'); key(input, 'Tab'); expect(input.value).toBe('model ');
    type(input, 'model ve'); key(input, 'Tab'); expect(input.value).toBe('model vessel ');
    act(() => { input.form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); });
    expect(useSceneStore.getState().studio.activeModel).toBe('vessel');
    expect(named('命令记录').textContent).toContain('model vessel');
  });
});

describe('file explorer and live monitor', () => {
  it('previews a file on selection, applies the actual preset on double click and reports invalid files', () => {
    const id = useOSStore.getState().openApp('files');
    render(<FileExplorerApp windowId={id} isFocused/>);
    click(named('presets'),true); click(named('solar.prism'));
    expect(named('文件预览').textContent).toContain('"preset": "solar"');
    expect(useSceneStore.getState().lighting.preset).toBe('astral');
    click(named('solar.prism'),true); expect(useSceneStore.getState().lighting.preset).toBe('solar');
    expect(useSceneStore.getState().studio.activeModel).toBe('helios');
    act(() => { useOSStore.getState().updateVFSFile('presets/solar.prism','bad json'); });
    click(named('solar.prism'),true);
    expect(useOSStore.getState().notifications.at(-1)?.tone).toBe('error');
    click(named('上一级')); click(named('shaders'),true); click(named('caustics.glsl'));
    expect(named('文件预览').textContent).toContain('float caustic');
  });
  it('samples actual renderer updates and restores a process in another workspace', () => {
    const os = useOSStore.getState();
    const a = os.openApp('terminal',{ workspace: 2, title: 'Field console' }); os.toggleMinimize(a);
    const id = os.openApp('monitor',{ workspace: 1 });
    render(<SystemMonitorApp windowId={id} isFocused/>);
    expect(container.textContent).toContain('等待采样');
    act(() => { useSceneStore.getState().updateTelemetry({ fps: 61, drawCalls: 37, triangles: 24680 });
      useSceneStore.getState().updateTelemetry({ fps: 59, drawCalls: 38, triangles: 24000 }); });
    expect(container.textContent).toContain('2 / 40'); expect(container.textContent).toContain('24,000');
    expect(container.querySelectorAll('polyline')).toHaveLength(3);
    click(container.querySelector('[title="切换到 Field console"]')!);
    expect(useOSStore.getState()).toMatchObject({ activeWorkspace: 2, focusedWindowId: a });
    expect(useOSStore.getState().windows.find(w => w.id === a)?.minimized).toBe(false);
  });
});

describe('keyboard Spotlight', () => {
  it('fuzzy-launches an app, applies a preset and closes on Escape', () => {
    useOSStore.getState().setBooted(true); render(<CommandSpotlight/>);
    key(window,'k',{ ctrlKey: true });
    let input = container.querySelector('input')!;
    expect(document.activeElement).toBe(input);
    type(input,'trmnl'); key(input,'Enter'); expect(currentWindow().appId).toBe('terminal');
    key(window,'k',{ metaKey: true }); input = container.querySelector('input')!;
    type(input,'nebula'); key(input,'Enter'); expect(useSceneStore.getState().lighting.preset).toBe('nebula');
    key(window,'k',{ ctrlKey: true }); input = container.querySelector('input')!;
    type(input,'no-such-entry-xyz'); expect(container.textContent).toContain('没有找到匹配项');
    key(input,'Escape'); expect(container.querySelector('[role="dialog"]')).toBeNull();
  });
  it('opens the matched document in a file preview and runs an entered terminal command', () => {
    function Surface() {
      const windows = useOSStore(s => s.windows);
      return <>{windows.map(w => w.appId === 'files' ? <FileExplorerApp key={w.id} windowId={w.id} isFocused/> : null)}<CommandSpotlight/></>;
    }
    useOSStore.getState().setBooted(true); render(<Surface/>);
    key(window,'k',{ ctrlKey: true }); let input = container.querySelector('input')!;
    type(input,'field-guide.md'); key(input,'Enter');
    expect(named('文件预览').textContent).toContain('# 光场操作手册');
    key(window,'k',{ ctrlKey: true }); input = container.querySelector('input')!;
    type(input,'bloom 0.5'); key(input,'Enter');
    expect(useSceneStore.getState().lighting.bloomIntensity).toBe(0.5);
  });
});
