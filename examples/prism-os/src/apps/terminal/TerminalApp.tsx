import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import { ChevronRight, CornerDownLeft, TerminalSquare } from 'lucide-react';
import type { AppWindowProps } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';
import { HOME_PATH } from '@/kernel';
import { completeTerminalLine, runTerminalLine } from './commands';

interface Entry { input: string; cwd: string; output: string; ok: boolean }
interface Session { entries: Entry[]; history: string[] }
const sessions = new Map<string, Session>();
const empty = (): Session => ({ entries: [], history: [] });

useOSStore.subscribe((s, prev) => {
  if (s.windows === prev.windows) return;
  for (const id of sessions.keys()) if (!s.windows.some(w => w.id === id)) sessions.delete(id);
});

function submitCommand(id: string, line: string) {
  const old = sessions.get(id) ?? empty(), os = useOSStore.getState();
  const history = [...old.history, line].slice(-200);
  const result = runTerminalLine(line, os, useSceneStore.getState(), history);
  const entry = { input: line, cwd: os.currentCwd, output: result.output, ok: result.ok };
  const next = { entries: result.clear ? [] : [...old.entries, entry].slice(-200), history };
  sessions.set(id, next);
  return next;
}

export function openTerminalCommand(line: string) {
  const id = useOSStore.getState().openApp('terminal');
  submitCommand(id, line);
}

function shortPath(path: string) {
  return path === HOME_PATH || path.startsWith(HOME_PATH + '/') ? '~' + path.slice(HOME_PATH.length) : path;
}

export function TerminalApp({ windowId, isFocused }: AppWindowProps) {
  const cwd = useOSStore(s => s.currentCwd), searching = useOSStore(s => s.spotlightOpen);
  const [session, setSession] = useState(() => sessions.get(windowId) ?? empty());
  const [line, setLine] = useState(''), [position, setPosition] = useState<number | null>(null);
  const [choices, setChoices] = useState<string[]>([]);
  const draft = useRef(''), input = useRef<HTMLInputElement>(null), output = useRef<HTMLDivElement>(null);
  useEffect(() => { if (isFocused && !searching) input.current?.focus({ preventScroll: true }); }, [isFocused, searching]);
  useEffect(() => { if (output.current) output.current.scrollTop = output.current.scrollHeight; }, [session]);

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    if (!line.trim()) return;
    setSession(submitCommand(windowId, line));
    setLine(''); setPosition(null); setChoices([]); draft.current = '';
  }
  function onKey(e: KeyboardEvent<HTMLInputElement>) {
    if (e.nativeEvent.isComposing) return;
    if (e.key === 'Tab' && !e.shiftKey && line.trim()) {
      e.preventDefault();
      const el = e.currentTarget, caret = el.selectionStart ?? line.length, end = el.selectionEnd ?? caret;
      const { input: completed, options } = completeTerminalLine(line.slice(0, caret));
      const rest = line.slice(end);
      const prefix = completed.endsWith(' ') && rest.startsWith(' ') ? completed.trimEnd() : completed;
      setLine(prefix + rest); setChoices(options.length === 1 ? [] : options);
      requestAnimationFrame(() => el.setSelectionRange(prefix.length, prefix.length));
      return;
    }
    if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') return;
    if (!session.history.length || (e.key === 'ArrowDown' && position === null)) return;
    e.preventDefault();
    if (position === null) draft.current = line;
    const next = (position ?? session.history.length) + (e.key === 'ArrowUp' ? -1 : 1);
    const index = Math.max(0, Math.min(session.history.length, next));
    setPosition(index === session.history.length ? null : index);
    setLine(session.history[index] ?? draft.current); setChoices([]);
  }
  return <section aria-label="Prism 终端" className="flex h-full min-h-0 flex-col bg-obsidian/75 font-mono text-[12px] text-optical">
    <header className="flex items-center gap-2 border-b border-prism/15 bg-prism/[0.035] px-4 py-2 text-prism">
      <TerminalSquare size={15}/><span>prism@local</span><span className="ml-auto truncate text-optical/60">{shortPath(cwd)}</span>
    </header>
    <div ref={output} role="log" aria-label="命令记录" aria-live="polite" className="min-h-0 flex-1 overflow-auto px-4 py-3 leading-6">
      {!session.entries.length && <p className="text-optical/55">输入 <span className="text-prism">help</span> 查看命令。</p>}
      {session.entries.map((entry, i) => <div key={i} className="mb-2">
        <div className="break-all"><span className="text-prism">{shortPath(entry.cwd)} ❯ </span>{entry.input}</div>
        {entry.output && <pre className={'whitespace-pre-wrap break-words font-mono leading-5 ' + (entry.ok ? 'text-optical/75' : 'text-caustic')}>{entry.output}</pre>}
      </div>)}
    </div>
    {choices.length > 1 && <p aria-live="polite" className="max-h-16 overflow-auto break-words px-4 py-1 text-[11px] text-dichroic">{choices.join('   ')}</p>}
    <form onSubmit={onSubmit} className="flex items-center gap-2 border-t border-prism/20 bg-midnight/70 px-3 py-2 focus-within:border-prism/70">
      <ChevronRight size={15} className="text-prism"/><input ref={input} aria-label="终端命令" autoComplete="off" autoCapitalize="off" spellCheck={false}
        value={line} onChange={e => { setLine(e.target.value); setChoices([]); setPosition(null); }} onKeyDown={onKey}
        className="min-w-0 flex-1 bg-transparent py-1 text-optical caret-prism outline-none"/>
      <button type="submit" aria-label="运行命令" className="rounded px-2 py-1 text-optical/65 hover:bg-prism/10 hover:text-prism focus-visible:outline-prism"><CornerDownLeft size={14}/></button>
    </form>
  </section>;
}
