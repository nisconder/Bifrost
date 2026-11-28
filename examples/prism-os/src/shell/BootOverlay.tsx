import { useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import { Sparkles, ArrowRight } from 'lucide-react';
import {
  SPRING_PRESETS,
  Z_LAYERS,
  useOSStore,
  useSceneStore,
} from '@/contracts';

export function BootOverlay() {
  const booted = useOSStore((s) => s.booted);
  const setBooted = useOSStore((s) => s.setBooted);
  const resetDemoDesktop = useOSStore((s) => s.resetDemoDesktop);
  const setCameraPreset = useSceneStore((s) => s.setCameraPreset);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);
  const updateLighting = useSceneStore((s) => s.updateLighting);

  const [awakening, setAwakening] = useState(false);

  const handleWake = () => {
    if (awakening) return;
    setAwakening(true);
    triggerPulse(1.6);
    updateLighting({ chromaticAberration: 0.0062 });
    setCameraPreset('desktop');

    window.setTimeout(() => {
      updateLighting({ chromaticAberration: 0.0018 });
      setBooted(true);
      resetDemoDesktop({ width: window.innerWidth, height: window.innerHeight });
    }, 620);
  };

  return (
    <AnimatePresence>
      {!booted && (
        <motion.div
          key="prism-boot"
          initial={{ opacity: 1 }}
          exit={{ opacity: 0, scale: 1.08, filter: 'blur(18px)' }}
          transition={{ duration: 0.75, ease: [0.22, 1, 0.36, 1] }}
          className="fixed inset-0 flex flex-col items-center justify-between px-6 py-12"
          style={{
            zIndex: Z_LAYERS.boot,
            background:
              'radial-gradient(circle at 50% 45%, rgba(92,225,230,0.08) 0%, rgba(7,10,18,0.52) 55%, rgba(5,7,14,0.82) 100%)',
          }}
        >
          {/* Top optical telemetry badge */}
          <motion.div
            initial={{ opacity: 0, y: -14 }}
            animate={{ opacity: 1, y: 0 }}
            transition={{ delay: 0.15, ...SPRING_PRESETS.boot }}
            className="flex items-center gap-3 rounded-full border border-white/15 bg-[#0E1525]/60 px-4 py-1.5 text-xs tracking-[0.2em] text-[#EBF4FF]/80 backdrop-blur-xl"
          >
            <span className="h-2 w-2 rounded-full bg-[#5CE1E6] shadow-[0_0_12px_#5CE1E6]" />
            <span>PRISM SPATIAL KERNEL v1.0</span>
            <span className="text-white/30">|</span>
            <span className="font-mono-tabular text-[#FFB86C]">OPTICAL ENGINE READY</span>
          </motion.div>

          {/* Center awakening focal control (leaves 3D prism clearly visible behind) */}
          <motion.div
            initial={{ opacity: 0, y: 24 }}
            animate={{
              opacity: awakening ? 0 : 1,
              y: awakening ? -16 : 0,
              scale: awakening ? 1.06 : 1,
            }}
            transition={{ delay: 0.25, ...SPRING_PRESETS.boot }}
            className="mt-auto mb-10 flex flex-col items-center text-center"
          >
            <h1 className="font-display text-5xl font-bold tracking-[0.24em] text-[#EBF4FF] drop-shadow-[0_0_32px_rgba(92,225,230,0.45)] sm:text-6xl">
              PRISM OS
            </h1>
            <p className="mt-3 max-w-md text-sm tracking-wide text-[#EBF4FF]/70">
              光学琉璃空间工作台 · 实时程序化 3D 建模与体积焦散渲染
            </p>

            <motion.button
              type="button"
              onClick={handleWake}
              whileHover={{ scale: 1.045 }}
              whileTap={{ scale: 0.96 }}
              className="group relative mt-8 flex items-center gap-3 overflow-hidden rounded-full border border-[#5CE1E6]/50 bg-[#0E1525]/70 px-8 py-3.5 text-sm font-semibold tracking-[0.16em] text-[#EBF4FF] shadow-[0_0_40px_-8px_rgba(92,225,230,0.6)] backdrop-blur-2xl transition-colors hover:border-[#5CE1E6] hover:bg-[#13203A]/80"
            >
              <Sparkles className="h-4 w-4 text-[#5CE1E6]" />
              <span>唤醒空间工作台</span>
              <ArrowRight className="h-4 w-4 text-[#FFB86C] transition-transform duration-300 group-hover:translate-x-1" />
            </motion.button>
          </motion.div>

          {/* Subtle keyboard hints */}
          <motion.div
            initial={{ opacity: 0 }}
            animate={{ opacity: 0.72 }}
            transition={{ delay: 0.55 }}
            className="flex items-center gap-5 text-[11px] tracking-wider text-[#EBF4FF]/55"
          >
            <span>Ctrl+K 全局检索</span>
            <span>•</span>
            <span>点击 3D 星盘核心触发光学脉冲</span>
            <span>•</span>
            <span>顶部按钮开启 3D 空间总览</span>
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
