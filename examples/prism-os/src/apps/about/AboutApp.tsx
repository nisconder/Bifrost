import { Compass, Layers, Sparkles, Keyboard } from 'lucide-react';
import type { AppWindowProps } from '@/contracts';

export function AboutApp(_props: AppWindowProps) {
  return (
    <div className="flex h-full flex-col justify-between overflow-y-auto p-5 text-[#EBF4FF]">
      <div>
        <div className="flex items-center gap-3">
          <div className="flex h-11 w-11 items-center justify-center rounded-2xl border border-[#5CE1E6]/50 bg-[#5CE1E6]/15 shadow-[0_0_24px_rgba(92,225,230,0.35)]">
            <Compass className="h-6 w-6 text-[#5CE1E6]" />
          </div>
          <div>
            <h2 className="font-display text-lg font-bold tracking-[0.14em]">PRISM OS</h2>
            <p className="text-xs text-[#EBF4FF]/65">
              Optical Glass Spatial Browser OS · v1.0 Joint Build
            </p>
          </div>
        </div>

        <p className="mt-4 text-xs leading-relaxed text-[#EBF4FF]/80">
          PRISM OS 由 Antigravity 与 Codex 通过 Harness Bridge 协同构建：融合多组高精度程序化
          3D 建模、自定义 GLSL 体积光与焦散着色器、物理折射玻璃窗口动效以及完整内核状态与虚拟文件系统。
        </p>

        <div className="mt-4 grid grid-cols-2 gap-2.5 text-[11px]">
          <div className="rounded-xl border border-white/10 bg-white/[0.04] p-3">
            <div className="flex items-center gap-1.5 font-semibold text-[#5CE1E6]">
              <Sparkles className="h-3.5 w-3.5" />
              <span>Antigravity 模块</span>
            </div>
            <p className="mt-1 text-[#EBF4FF]/65">
              3D 光学圣殿、6+ 组程序化 3D 建模、GLSL 体积光/焦散/粒子、光学琉璃 Shell、3D 工坊与声光合成器
            </p>
          </div>
          <div className="rounded-xl border border-white/10 bg-white/[0.04] p-3">
            <div className="flex items-center gap-1.5 font-semibold text-[#FFB86C]">
              <Layers className="h-3.5 w-3.5" />
              <span>Codex 模块</span>
            </div>
            <p className="mt-1 text-[#EBF4FF]/65">
              OS 窗口物理内核、虚拟文件系统（VFS）、Prism 终端、空间文件管理器、遥测监视器与全局 Spotlight
            </p>
          </div>
        </div>
      </div>

      <div className="mt-4 rounded-xl border border-white/10 bg-white/[0.03] p-3 text-[11px]">
        <div className="mb-2 flex items-center gap-1.5 font-semibold text-[#EBF4FF]/90">
          <Keyboard className="h-3.5 w-3.5 text-[#A78BFA]" />
          <span>快捷操作</span>
        </div>
        <div className="grid grid-cols-2 gap-y-1 text-[#EBF4FF]/70">
          <span>Ctrl + K</span>
          <span>全局 Spotlight 检索</span>
          <span>Alt + 1 / 2 / 3</span>
          <span>切换空间工作区</span>
          <span>Alt + M</span>
          <span>3D 空间总览（Mission Control）</span>
          <span>点击 3D 星盘核心</span>
          <span>释放光学冲击波与陀螺脉冲</span>
        </div>
      </div>
    </div>
  );
}
