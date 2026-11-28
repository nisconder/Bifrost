import { useEffect, useState } from 'react';
import { Activity, ArrowUpRight, Layers3 } from 'lucide-react';
import type { AppWindowProps, SceneTelemetry } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';

const metrics = [
  { key: 'fps', label: '帧率', unit: 'FPS', color: 'text-prism' },
  { key: 'drawCalls', label: '绘制调用', unit: 'calls', color: 'text-caustic' },
  { key: 'triangles', label: '三角面', unit: 'triangles', color: 'text-dichroic' },
] as const;

function Trace({ values }: { values: number[] }) {
  if (!values.length) return <span className="text-[10px] text-optical/55">等待采样</span>;
  const low = Math.min(...values), high = Math.max(...values);
  const points = values.map((n, i) => {
    const x = 108 - (values.length - 1 - i) * (106 / 39);
    const y = high === low ? 15 : 27 - 24 * (n - low) / (high - low);
    return [x, y];
  });
  const end = points[points.length - 1];
  return <svg viewBox="0 0 110 30" className="h-8 w-full" preserveAspectRatio="none" aria-hidden="true">
    <path d="M0 28H110 M0 15H110 M0 2H110" stroke="currentColor" opacity=".12" vectorEffect="non-scaling-stroke" />
    <polyline points={points.map(p => p.join(',')).join(' ')} fill="none" stroke="currentColor" strokeWidth="1.6" vectorEffect="non-scaling-stroke"/>
    <circle cx={end[0]} cy={end[1]} r="1.7" fill="currentColor"/>
  </svg>;
}

function hasReadings(t: SceneTelemetry) { return t.fps > 0 || t.drawCalls > 0 || t.triangles > 0; }

export function SystemMonitorApp(_props: AppWindowProps) {
  const [samples, setSamples] = useState(() => {
    const t = useSceneStore.getState().telemetry;
    return hasReadings(t) ? [t] : [];
  });
  useEffect(() => useSceneStore.subscribe((s, prev) => {
    const t = s.telemetry, old = prev.telemetry;
    if (t === old || !hasReadings(t)) return;
    if (t.lastPulseAt !== old.lastPulseAt && t.fps === old.fps && t.drawCalls === old.drawCalls && t.triangles === old.triangles) return;
    setSamples(history => [...history.slice(-39), t]);
  }), []);
  const windows = useOSStore(s => s.windows);
  const focus = useOSStore(s => s.focusWindow);
  const focused = useOSStore(s => s.focusedWindowId);
  const last = samples.at(-1);
  return <section aria-label="系统遥测" className="h-full overflow-auto bg-obsidian/40 p-4 text-xs text-optical">
    <header className="mb-2 flex items-center justify-between">
      <h2 className="flex items-center gap-2 font-display text-sm font-semibold"><Activity size={15} className="text-prism"/> 渲染遥测</h2>
      <span className="font-mono text-[10px] text-optical/60">{samples.length} / 40 采样</span>
    </header>
    <dl className="divide-y divide-white/10 rounded-lg border border-white/10 bg-midnight/50 px-3">
      {metrics.map(m => <div key={m.key} className="grid grid-cols-[minmax(4rem,.75fr)_minmax(4.5rem,1fr)_minmax(3rem,1fr)] items-center gap-2 py-2">
        <dt className="text-optical/75">{m.label}<small className="block font-mono text-[9px] text-optical/50">{m.unit}</small></dt>
        <dd className={'font-mono-tabular text-base ' + m.color}>{last ? last[m.key].toLocaleString('zh-CN') : '—'}</dd>
        <dd className={m.color}><Trace values={samples.map(t => t[m.key])}/></dd>
      </div>)}
    </dl>
    <h2 className="mb-1 mt-4 flex items-center gap-2 font-display text-sm font-semibold"><Layers3 size={14} className="text-dichroic"/>窗口进程 <span className="font-mono text-xs text-optical/55">{windows.length}</span></h2>
    {!windows.length && <p className="py-2 text-optical/60">当前没有打开的窗口</p>}
    {windows.map(w => <button key={w.id} title={'切换到 ' + w.title} onClick={() => focus(w.id)}
      className="flex w-full items-center gap-2 rounded-md border-b border-white/5 px-1 py-2 text-left hover:bg-white/5 focus-visible:outline-prism">
      <i className="h-1.5 w-1.5 shrink-0 rounded-full" style={{ background: w.accentColor }}/>
      <span className="min-w-0 flex-1 truncate">{w.title}</span><span className="text-[10px] text-optical/60">{w.minimized ? '已最小化' : w.id === focused ? '焦点' : '运行中'}</span>
      <span className="font-mono text-[10px] text-dichroic">WS {w.workspace}</span><ArrowUpRight size={12}/>
    </button>)}
  </section>;
}
