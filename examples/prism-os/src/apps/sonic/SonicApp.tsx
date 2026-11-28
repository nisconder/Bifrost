import { useEffect, useRef, useState } from 'react';
import { Play, Square, AudioLines, Sparkles } from 'lucide-react';
import {
  LIGHTING_PRESETS,
  type AppWindowProps,
  getSceneStoreState,
  useSceneStore,
} from '@/contracts';

const PENTATONIC_HZ = [220, 261.63, 293.66, 329.63, 392.0, 440.0, 523.25, 587.33];

interface SonicEngineSnapshot {
  playing: boolean;
  tempo: number;
}

/**
 * Shared singleton Web Audio synthesizer engine.
 * Ensures all Sonic views stay in sync on playing state, BPM tempo, and a single FFT analyser feed.
 */
class SonicResonanceEngine {
  private audioCtx: AudioContext | null = null;
  private analyser: AnalyserNode | null = null;
  private filter: BiquadFilterNode | null = null;
  private padOscs: OscillatorNode[] = [];
  private stepTimer: number | null = null;
  private rafId: number | null = null;
  private step = 0;
  private bins = new Uint8Array(128);
  private playing = false;
  private tempo = 96;
  private listeners = new Set<() => void>();

  getSnapshot(): SonicEngineSnapshot {
    return { playing: this.playing, tempo: this.tempo };
  }

  subscribe(listener: () => void): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }

  private emit() {
    this.listeners.forEach((fn) => fn());
  }

  readSpectrum(target: Uint8Array<ArrayBuffer>, idlePhase: number): void {
    if (this.analyser && this.playing) {
      this.analyser.getByteFrequencyData(target);
      return;
    }
    for (let i = 0; i < Math.min(64, target.length); i++) {
      target[i] = Math.round((Math.sin(idlePhase * 1.4 + i * 0.25) * 0.5 + 0.5) * 36);
    }
  }

  private scheduleSteps() {
    if (this.stepTimer !== null) {
      window.clearInterval(this.stepTimer);
      this.stepTimer = null;
    }
    if (!this.playing) return;

    const triggerNote = () => {
      if (!this.audioCtx || !this.filter) return;
      const now = this.audioCtx.currentTime;
      const noteFreq = PENTATONIC_HZ[(this.step * 3 + (this.step % 4)) % PENTATONIC_HZ.length];

      const osc = this.audioCtx.createOscillator();
      const env = this.audioCtx.createGain();
      osc.type = 'sine';
      osc.frequency.setValueAtTime(noteFreq, now);

      env.gain.setValueAtTime(0.001, now);
      env.gain.exponentialRampToValueAtTime(0.26, now + 0.03);
      env.gain.exponentialRampToValueAtTime(0.001, now + 0.62);

      osc.connect(env);
      env.connect(this.filter);
      osc.start(now);
      osc.stop(now + 0.68);

      if (this.step % 4 === 0) {
        getSceneStoreState().triggerPulse(0.65);
      }
      this.step += 1;
    };

    const intervalMs = Math.max(180, Math.round(60000 / this.tempo / 2));
    this.stepTimer = window.setInterval(triggerNote, intervalMs);
  }

  private startTelemetryLoop() {
    if (this.rafId !== null) return;
    const tick = () => {
      if (!this.playing || !this.analyser) {
        this.rafId = null;
        return;
      }
      this.rafId = window.requestAnimationFrame(tick);
      this.analyser.getByteFrequencyData(this.bins);
      let bSum = 0;
      let tSum = 0;
      let total = 0;
      for (let i = 0; i < 64; i++) {
        const val = this.bins[i] / 255;
        total += val;
        if (i < 12) bSum += val;
        if (i >= 24) tSum += val;
      }
      getSceneStoreState().setAudioReactive({
        playing: true,
        energy: Math.min(1, total / 42),
        bass: Math.min(1, bSum / 10),
        treble: Math.min(1, tSum / 30),
      });
    };
    this.rafId = window.requestAnimationFrame(tick);
  }

  start() {
    if (this.playing) return;
    const AudioCtx =
      window.AudioContext ||
      (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
    const ctx = new AudioCtx();
    const analyser = ctx.createAnalyser();
    analyser.fftSize = 256;
    analyser.smoothingTimeConstant = 0.82;

    const master = ctx.createGain();
    master.gain.value = 0.22;

    const filter = ctx.createBiquadFilter();
    filter.type = 'lowpass';
    filter.frequency.value = 1400;
    filter.Q.value = 1.8;

    filter.connect(master);
    master.connect(analyser);
    analyser.connect(ctx.destination);

    const droneFreqs = [110, 164.81, 220.4];
    const oscs = droneFreqs.map((f, idx) => {
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = idx === 0 ? 'sine' : 'triangle';
      osc.frequency.value = f;
      gain.gain.value = idx === 0 ? 0.35 : 0.14;
      osc.connect(gain);
      gain.connect(filter);
      osc.start();
      return osc;
    });

    this.audioCtx = ctx;
    this.analyser = analyser;
    this.filter = filter;
    this.padOscs = oscs;
    this.playing = true;
    this.step = 0;

    getSceneStoreState().setAudioReactive({ playing: true });
    this.scheduleSteps();
    this.startTelemetryLoop();
    this.emit();
  }

  stop() {
    if (this.stepTimer !== null) {
      window.clearInterval(this.stepTimer);
      this.stepTimer = null;
    }
    if (this.rafId !== null) {
      window.cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
    this.padOscs.forEach((osc) => {
      try {
        osc.stop();
        osc.disconnect();
      } catch {
        // already stopped
      }
    });
    this.padOscs = [];
    if (this.audioCtx) {
      void this.audioCtx.close();
      this.audioCtx = null;
    }
    this.analyser = null;
    this.filter = null;
    this.playing = false;
    getSceneStoreState().setAudioReactive({ playing: false, energy: 0, bass: 0, treble: 0 });
    this.emit();
  }

  setTempo(nextTempo: number) {
    const clamped = Math.max(64, Math.min(148, Math.round(nextTempo)));
    if (clamped === this.tempo) return;
    this.tempo = clamped;
    if (this.playing) {
      this.scheduleSteps();
    }
    this.emit();
  }
}

export const sonicEngine = new SonicResonanceEngine();

export function SonicApp(_props: AppWindowProps) {
  const lighting = useSceneStore((s) => s.lighting);
  const audio = useSceneStore((s) => s.audio);
  const palette = LIGHTING_PRESETS[lighting.preset];

  const [snap, setSnap] = useState<SonicEngineSnapshot>(() => sonicEngine.getSnapshot());
  const canvasRef = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    setSnap(sonicEngine.getSnapshot());
    return sonicEngine.subscribe(() => setSnap(sonicEngine.getSnapshot()));
  }, []);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx2d = canvas.getContext('2d');
    if (!ctx2d) return;

    const bins = new Uint8Array(128);
    let phase = 0;
    let rafId = 0;

    const draw = () => {
      rafId = window.requestAnimationFrame(draw);
      phase += 0.03;

      const w = canvas.width;
      const h = canvas.height;
      ctx2d.clearRect(0, 0, w, h);

      sonicEngine.readSpectrum(bins, phase);

      const cx = w / 2;
      const cy = h / 2;
      const baseR = Math.min(w, h) * 0.28;

      ctx2d.save();
      ctx2d.translate(cx, cy);

      const grad = ctx2d.createRadialGradient(0, 0, baseR * 0.2, 0, 0, baseR * 1.5);
      grad.addColorStop(0, `${palette.primaryLight}44`);
      grad.addColorStop(0.6, `${palette.secondaryLight}22`);
      grad.addColorStop(1, 'transparent');
      ctx2d.fillStyle = grad;
      ctx2d.beginPath();
      ctx2d.arc(0, 0, baseR * 1.5, 0, Math.PI * 2);
      ctx2d.fill();

      const bars = 48;
      for (let i = 0; i < bars; i++) {
        const angle = (i / bars) * Math.PI * 2 - Math.PI / 2;
        const mag = (bins[i] / 255) * (baseR * 0.85) + 4;
        const x1 = Math.cos(angle) * baseR;
        const y1 = Math.sin(angle) * baseR;
        const x2 = Math.cos(angle) * (baseR + mag);
        const y2 = Math.sin(angle) * (baseR + mag);

        ctx2d.strokeStyle = i % 3 === 0 ? palette.rimLight : palette.primaryLight;
        ctx2d.lineWidth = 2.6;
        ctx2d.lineCap = 'round';
        ctx2d.beginPath();
        ctx2d.moveTo(x1, y1);
        ctx2d.lineTo(x2, y2);
        ctx2d.stroke();
      }
      ctx2d.restore();
    };

    draw();
    return () => {
      window.cancelAnimationFrame(rafId);
    };
  }, [palette.primaryLight, palette.rimLight, palette.secondaryLight]);

  return (
    <div className="flex h-full min-h-0 flex-col justify-between p-4 text-[#EBF4FF]">
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <AudioLines className="h-4 w-4 text-[#A78BFA]" />
          <div>
            <p className="font-display text-xs font-semibold">光学晶振环境合成器</p>
            <p className="text-[10px] text-[#EBF4FF]/55">
              单实例共享引擎 · 实时 FFT 驱动桌面 3D 棱镜星盘与光子粒子
            </p>
          </div>
        </div>
        <button
          type="button"
          onClick={() => (snap.playing ? sonicEngine.stop() : sonicEngine.start())}
          className={`flex items-center gap-1.5 rounded-xl border px-3.5 py-1.5 text-xs font-semibold transition ${
            snap.playing
              ? 'border-rose-400/60 bg-rose-500/20 text-rose-200'
              : 'border-[#5CE1E6]/60 bg-[#5CE1E6]/18 text-[#5CE1E6] hover:bg-[#5CE1E6]/28'
          }`}
        >
          {snap.playing ? <Square className="h-3.5 w-3.5" /> : <Play className="h-3.5 w-3.5" />}
          <span>{snap.playing ? '停止谐振' : '启动声光谐振'}</span>
        </button>
      </div>

      {/* Live Circular Optical Spectrum Visualizer */}
      <div className="relative my-2 flex min-h-0 flex-1 items-center justify-center overflow-hidden rounded-xl border border-white/10 bg-[#050812]/70">
        <canvas ref={canvasRef} width={440} height={220} className="h-full w-full" />
        <div className="pointer-events-none absolute flex flex-col items-center">
          <Sparkles className="h-4 w-4 text-[#5CE1E6]" />
          <span className="mt-1 font-mono-tabular text-xs font-semibold text-[#EBF4FF]">
            {Math.round(audio.energy * 100)}%
          </span>
          <span className="text-[9px] tracking-widest text-[#EBF4FF]/50">RESONANCE</span>
        </div>
      </div>

      {/* Controls & Telemetry */}
      <div className="flex items-center justify-between gap-4 rounded-xl border border-white/10 bg-white/[0.03] px-3.5 py-2.5 text-[11px]">
        <div className="flex flex-1 items-center gap-3">
          <span className="shrink-0 text-[#EBF4FF]/70">脉冲节拍</span>
          <input
            type="range"
            min={64}
            max={148}
            step={4}
            value={snap.tempo}
            onChange={(e) => sonicEngine.setTempo(parseInt(e.target.value, 10))}
            className="prism-slider flex-1"
          />
          <span className="font-mono-tabular text-[#FFB86C]">{snap.tempo} BPM</span>
        </div>
        <div className="flex items-center gap-3 font-mono-tabular text-[10px] text-[#EBF4FF]/65">
          <span>BASS {Math.round(audio.bass * 100)}</span>
          <span>HI {Math.round(audio.treble * 100)}</span>
        </div>
      </div>
    </div>
  );
}
