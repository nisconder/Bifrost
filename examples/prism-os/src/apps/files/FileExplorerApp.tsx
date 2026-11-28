import { useMemo, useRef } from 'react';
import { ArrowUp, BookOpen, Braces, ChevronRight, FileCode2, FileText, Folder, FolderOpen, Home, Sparkles } from 'lucide-react';
import { create } from 'zustand';
import { LIGHTING_PRESETS, type AppWindowProps, type LightingPresetId, type VFSNode } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';
import { basename, HOME_PATH, listDirectory, parentPath } from '@/kernel/vfs';
import './explorer.css';

interface FileView { folder: string; selected: string | null }
const useFileViews = create<{ views: Record<string, FileView> }>(() => ({ views: {} }));

function show(id: string, folder: string, selected: string | null = null) {
  useFileViews.setState(s => ({ views: { ...s.views, [id]: { folder, selected } } }));
}

useOSStore.subscribe((s, prev) => {
  if (s.windows === prev.windows) return;
  const views = useFileViews.getState().views;
  const closed = Object.keys(views).filter(id => !s.windows.some(w => w.id === id));
  if (!closed.length) return;
  const next = { ...views };
  for (const id of closed) delete next[id];
  useFileViews.setState({ views: next });
});

export function openFileInExplorer(node: VFSNode) {
  const id = useOSStore.getState().openApp('files');
  if (node.type === 'folder') show(id, node.path);
  else show(id, parentPath(node.path), node.path);
}

export function applyPresetFile(node: VFSNode) {
  const scene = useSceneStore.getState();
  const result = scene.applyPrismFileContent(node.content ?? '');
  if (result.ok) scene.triggerPulse(0.8);
  useOSStore.getState().pushNotification({ title: result.ok ? '已应用光效' : '无法应用预设',
    body: result.ok ? node.name : result.error ?? node.name, tone: result.ok ? 'prism' : 'error' });
  return result;
}

function fileIcon(node: VFSNode) {
  if (node.type === 'folder') return Folder;
  if (node.ext === 'prism') return Sparkles;
  if (node.ext === 'glsl') return FileCode2;
  if (node.ext === 'md') return BookOpen;
  return node.ext === 'json' ? Braces : FileText;
}

function paletteFor(node: VFSNode) {
  if (node.ext !== 'prism') return;
  try {
    const id: unknown = JSON.parse(node.content ?? '').preset;
    if (typeof id === 'string' && Object.hasOwn(LIGHTING_PRESETS, id)) return LIGHTING_PRESETS[id as LightingPresetId];
  } catch { /* Keep showing the raw file when a custom preset is malformed. */ }
}

export function FileExplorerApp({ windowId }: AppWindowProps) {
  const nodes = useOSStore(s => s.vfsNodes);
  const initial = useRef<FileView>({ folder: useOSStore.getState().currentCwd, selected: null });
  const view = useFileViews(s => s.views[windowId]) ?? initial.current;
  let folder = view.folder;
  while (!nodes[folder] && folder !== '/') folder = parentPath(folder);
  const entries = useMemo(() => listDirectory(nodes, folder), [nodes, folder]);
  const selected = view.selected ? nodes[view.selected] : undefined;
  const palette = selected && paletteFor(selected);
  const crumbs = folder.split('/').filter(Boolean);
  const navigate = (path: string) => show(windowId, path);

  function activate(node: VFSNode) {
    if (node.type === 'folder') navigate(node.path);
    else {
      show(windowId, folder, node.path);
      if (node.ext === 'prism') applyPresetFile(node);
    }
  }

  return <section aria-label="空间文件管理器" className="prism-file-app flex h-full min-h-0 flex-col text-xs text-optical">
    <nav aria-label="文件路径" className="flex shrink-0 items-center gap-1 overflow-x-auto border-b border-white/10 bg-midnight/60 px-2 py-1.5">
      <button title="个人目录" aria-label="个人目录" onClick={() => navigate(HOME_PATH)} className="rounded p-1.5 text-caustic hover:bg-caustic/10 focus-visible:outline-caustic"><Home size={15}/></button>
      <button aria-label="上一级" disabled={folder === '/'} onClick={() => navigate(parentPath(folder))} className="rounded p-1.5 text-optical/70 hover:bg-white/10 focus-visible:outline-caustic disabled:opacity-40"><ArrowUp size={15}/></button>
      <button onClick={() => navigate('/')} className="ml-1 rounded px-1.5 font-mono text-optical/60 hover:text-caustic" aria-label="根目录">/</button>
      {crumbs.map((part, i) => <span key={i} className="flex shrink-0 items-center gap-1 text-optical/45">
        <ChevronRight size={11}/><button aria-current={i === crumbs.length - 1 ? 'page' : undefined}
          className="rounded px-1 font-mono text-optical/85 hover:text-caustic" onClick={() => navigate('/' + crumbs.slice(0, i + 1).join('/'))}>{part}</button>
      </span>)}
    </nav>
    <div className="prism-file-panes min-h-0 flex-1">
      <div aria-label="目录内容" className="min-h-0 overflow-auto bg-obsidian/30 p-2">
        {entries.map(n => {
          const Icon = fileIcon(n);
          return <button key={n.path} aria-label={n.name} aria-pressed={n.path === selected?.path} title={n.path}
            onClick={() => show(windowId, folder, n.path)} onDoubleClick={() => activate(n)}
            onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); activate(n); } }}
            className={'mb-0.5 flex w-full items-center gap-2.5 rounded-lg border px-2.5 py-2 text-left focus-visible:outline-caustic ' +
              (selected?.path === n.path ? 'border-caustic/40 bg-caustic/10' : 'border-transparent hover:bg-optical/5')}>
            <Icon size={17} className={n.type === 'folder' ? 'shrink-0 text-caustic' : n.ext === 'prism' ? 'shrink-0 text-dichroic' : 'shrink-0 text-prism'}/>
            <span className="truncate font-mono">{n.name}</span>
          </button>;
        })}
        {!entries.length && <p className="px-2 py-4 text-optical/60">文件夹为空</p>}
      </div>
      <aside aria-label="文件预览" className="prism-file-inspector min-h-0 overflow-auto bg-midnight/45 p-3.5">
        {!selected ? <div className="flex h-full min-h-16 flex-col items-center justify-center gap-2 text-center text-optical/60">
          <FolderOpen size={23} strokeWidth={1.4} className="text-caustic/75"/><p>选择文件以预览</p>
        </div> : <>
          <p className="break-all font-display text-sm font-semibold">{selected.name}</p>
          <p className="mt-1 font-mono text-[10px] uppercase tracking-wider text-optical/60">
            {selected.type === 'folder' ? (selected.children?.length ?? 0) + ' 项' : (selected.ext ?? 'file') + ' · ' + new Blob([selected.content ?? '']).size + ' B'}
          </p>
          {palette && <div className="mt-3 flex h-2 overflow-hidden rounded-full" aria-label={palette.label}>
            {[palette.bg, palette.primaryLight, palette.secondaryLight, palette.rimLight].map((color,i) => <span key={i} className="flex-1" style={{ background: color }}/>)}
          </div>}
          {selected.type === 'folder' || selected.ext === 'prism' ? <button onClick={() => activate(selected)}
            className="my-3 flex items-center gap-1.5 rounded-md border border-caustic/45 bg-caustic/10 px-2.5 py-1.5 text-caustic hover:bg-caustic/20 focus-visible:outline-caustic">
            {selected.type === 'folder' ? <FolderOpen size={13}/> : <Sparkles size={13}/>}
            {selected.type === 'folder' ? '打开文件夹' : '应用光效'}
          </button> : null}
          {selected.type === 'file' && <pre className="mt-2 whitespace-pre-wrap break-words border-t border-white/10 pt-3 font-mono text-[11px] leading-relaxed text-optical/80">{selected.content || '（空文件）'}</pre>}
        </>}
      </aside>
    </div>
    <footer className="flex shrink-0 items-center justify-between gap-3 border-t border-white/10 px-3 py-1 font-mono text-[10px] text-optical/60">
      <span className="truncate">{basename(folder)}</span><span>{entries.length} 项</span>
    </footer>
  </section>;
}
