import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { AppWindow, ArrowDown, ArrowUp, Command, CornerDownLeft, File, Search, Sparkles, X } from 'lucide-react';
import { APP_LIST, LIGHTING_PRESETS, Z_LAYERS, type VFSNode } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';
import { applyPresetFile, openFileInExplorer } from '@/apps/files/FileExplorerApp';
import { openTerminalCommand } from '@/apps/terminal/TerminalApp';
import { terminalCommands } from '@/apps/terminal/commands';

type Kind = 'app' | 'file' | 'preset' | 'command';
interface Item { id: string; kind: Kind; label: string; detail: string; terms: string[]; run: () => void }
const kindLabels = { app: '应用', file: '文件', preset: '光效', command: '命令' };
const icons = { app: AppWindow, file: File, preset: Sparkles, command: Command };

function rank(query: string, term: string): number {
  const text = term.toLowerCase();
  if (text === query) return 1000;
  const index = text.indexOf(query);
  if (index >= 0) return (index === 0 ? 800 : 500) - Math.min(index, 100) - Math.min(text.length, 50) / 100;
  let pos = 0, first = -1, last = -1;
  for (const c of query) {
    pos = text.indexOf(c, pos);
    if (pos < 0) return -1;
    if (first < 0) first = pos;
    last = pos++;
  }
  return 200 - Math.min(150, last - first + first / 2);
}

function catalog(nodes: Record<string,VFSNode>): Item[] {
  const apps: Item[] = APP_LIST.map(app => ({ id: 'app/' + app.id, kind: 'app', label: app.title, detail: app.id,
    terms: [app.id, app.title, app.shortTitle], run: () => { useOSStore.getState().openApp(app.id); } }));
  const presets: Item[] = Object.values(LIGHTING_PRESETS).map(p => ({ id: 'preset/' + p.id, kind: 'preset',
    label: p.label, detail: p.id, terms: [p.id, p.label, p.subtitle],
    run: () => { const scene = useSceneStore.getState(); scene.applyPreset(p.id); scene.triggerPulse(0.8); } }));
  const files: Item[] = Object.values(nodes).filter(n => n.type === 'file').map(n => ({ id: 'file' + n.path,
    kind: 'file', label: n.name, detail: n.path, terms: [n.name, n.path],
    run: () => { if (n.ext === 'prism') applyPresetFile(n); else openFileInExplorer(n); } }));
  const commands: Item[] = ['mission','pulse','neofetch','tree','workspace 1','workspace 2','workspace 3'].map(line => ({
    id: 'cmd/' + line, kind: 'command', label: line, detail: 'Prism Terminal', terms: [line],
    run: () => openTerminalCommand(line),
  }));
  return [...apps, ...presets, ...files, ...commands];
}

export function CommandSpotlight() {
  const open = useOSStore(s => s.spotlightOpen), booted = useOSStore(s => s.booted);
  const nodes = useOSStore(s => s.vfsNodes), setOpen = useOSStore(s => s.setSpotlight);
  const [query, setQuery] = useState(''), [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null), dialog = useRef<HTMLDivElement>(null);
  const listId = useId(), data = useMemo(() => catalog(nodes), [nodes]);
  const results = useMemo(() => {
    const raw = query.trim(), q = raw.toLowerCase();
    if (!q) return data;
    const hits = data.map(item => ({ item, score: Math.max(...item.terms.map(term => rank(q,term))) }))
      .filter(hit => hit.score >= 0).sort((a,b) => b.score - a.score).map(hit => hit.item);
    if (Object.hasOwn(terminalCommands, raw.split(/\s/)[0]) && !hits.some(hit => hit.kind === 'command' && hit.label === raw)) {
      hits.unshift({ id: 'run', kind: 'command', label: raw, detail: 'Prism Terminal', terms: [],
        run: () => openTerminalCommand(raw) });
    }
    return hits;
  }, [data,query]);
  const selected = Math.min(active, Math.max(0,results.length - 1));

  useEffect(() => {
    function shortcut(e: globalThis.KeyboardEvent) {
      if (!booted || e.defaultPrevented || e.repeat || e.isComposing) return;
      if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'k') {
        e.preventDefault(); e.stopImmediatePropagation(); useOSStore.getState().toggleSpotlight();
      }
    }
    window.addEventListener('keydown',shortcut,true);
    return () => window.removeEventListener('keydown',shortcut,true);
  }, [booted]);

  useEffect(() => {
    if (!open || !booted) return;
    const previous = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setQuery(''); setActive(0); input.current?.focus();
    return () => { if (previous?.isConnected && (!document.activeElement || document.activeElement === document.body)) previous.focus(); };
  }, [open,booted]);
  useEffect(() => {
    if (open) document.getElementById(listId + '-' + selected)?.scrollIntoView?.({ block: 'nearest' });
  }, [open,selected,listId]);

  if (!open || !booted) return null;
  function choose(item?: Item) { if (item) { setOpen(false); item.run(); } }
  function onKey(e: KeyboardEvent<HTMLDivElement>) {
    if (e.nativeEvent.isComposing) return;
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); setOpen(false); }
    if (e.key === 'Tab') {
      const buttons = dialog.current?.querySelectorAll<HTMLElement>('input,button:not([tabindex="-1"])');
      if (!buttons?.length) return;
      const first = buttons[0], last = buttons[buttons.length - 1];
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault(); if (results.length) setActive((selected + (e.key === 'ArrowDown' ? 1 : -1) + results.length) % results.length);
    }
    if (e.key === 'Enter' && e.target === input.current) { e.preventDefault(); choose(results[selected]); }
  }
  return <div className="fixed inset-0 flex justify-center bg-obsidian/60 px-3 pt-[min(14vh,7rem)] backdrop-blur-sm"
    style={{ zIndex: Z_LAYERS.spotlight }} onMouseDown={e => { if (e.target === e.currentTarget) setOpen(false); }}>
    <div ref={dialog} role="dialog" aria-modal="true" aria-label="全局检索" onKeyDown={onKey}
      className="prism-glass flex h-fit max-h-[76dvh] w-full max-w-xl flex-col overflow-hidden rounded-2xl text-optical">
      <div className="flex items-center gap-3 border-b border-prism/25 px-4 py-3">
        <Search size={20} className="shrink-0 text-prism"/>
        <input ref={input} role="combobox" aria-expanded="true" aria-label="搜索应用、文件、光效或命令" aria-autocomplete="list"
          aria-controls={listId} aria-activedescendant={results.length ? listId + '-' + selected : undefined}
          placeholder="搜索应用、文件、光效或命令" autoComplete="off" spellCheck={false} value={query}
          onChange={e => { setQuery(e.target.value); setActive(0); }} className="min-w-0 flex-1 bg-transparent py-1 text-sm outline-none placeholder:text-optical/55"/>
        <button onClick={() => setOpen(false)} aria-label="关闭检索" className="rounded p-1.5 text-optical/60 hover:text-optical focus-visible:outline-prism"><X size={15}/></button>
      </div>
      <div id={listId} role="listbox" aria-label="检索结果" className="min-h-0 overflow-auto p-2">
        {results.map((item,i) => {
          const Icon = icons[item.kind];
          return <button key={item.id} id={listId + '-' + i} role="option" aria-selected={selected === i}
            tabIndex={-1} onMouseDown={e => e.preventDefault()} onMouseEnter={() => setActive(i)} onClick={() => choose(item)}
            className={'flex w-full items-center gap-3 rounded-lg border px-3 py-2 text-left ' +
              (selected === i ? 'border-prism/35 bg-prism/10' : 'border-transparent')}>
            <Icon size={16} className={item.kind === 'file' ? 'text-caustic' : item.kind === 'preset' ? 'text-dichroic' : 'text-prism'}/>
            <span className="min-w-0 flex-1"><span className="block truncate text-sm">{item.label}</span><span className="block truncate font-mono text-[10px] text-optical/60">{item.detail}</span></span>
            <span className="text-[10px] text-optical/55">{kindLabels[item.kind]}</span>
          </button>;
        })}
      </div>
      {!results.length && <p role="status" className="px-5 pb-5 text-sm text-optical/65">没有找到匹配项</p>}
      <div className="flex items-center justify-end gap-1 border-t border-white/10 px-4 py-2 text-[10px] text-optical/60">
        <ArrowUp size={11}/><ArrowDown size={11}/><span className="mr-3">选择</span><CornerDownLeft size={12}/><span>打开</span>
      </div>
    </div>
  </div>;
}
