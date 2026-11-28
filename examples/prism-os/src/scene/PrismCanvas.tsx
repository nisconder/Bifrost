import React, { Suspense, useMemo, useRef, useState } from 'react';
import { Canvas, useFrame, useThree } from '@react-three/fiber';
import {
  Bloom,
  ChromaticAberration,
  EffectComposer,
  ToneMapping,
  Vignette,
} from '@react-three/postprocessing';
import { BlendFunction, ToneMappingMode } from 'postprocessing';
import * as THREE from 'three';
import {
  LIGHTING_PRESETS,
  getSceneStoreState,
  useSceneStore,
  Z_LAYERS,
} from '@/contracts';
import { OpticalLightRig } from './lighting/OpticalLightRig';
import { PrismCoreModel } from './models/PrismCoreModel';
import { ResonatorStage } from './models/ResonatorStage';
import { DataMonolithCluster } from './models/DataMonolithCluster';
import { StudioSculpture } from './models/StudioSculptures';
import { CameraRig } from './camera/CameraRig';

function DesktopCenterpiece() {
  const studio = useSceneStore((s) => s.studio);
  const lighting = useSceneStore((s) => s.lighting);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);
  const palette = LIGHTING_PRESETS[lighting.preset];
  const stageRef = useRef<THREE.Group>(null);

  useFrame((state, rawDelta) => {
    if (!stageRef.current) return;
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const { audio } = getSceneStoreState();
    stageRef.current.position.y = 0.85 + Math.sin(t * 0.9) * 0.12 + audio.bass * 0.1;
    const targetScale = 1.04 + audio.bass * 0.06;
    const next = THREE.MathUtils.lerp(stageRef.current.scale.x, targetScale, delta * 5);
    stageRef.current.scale.setScalar(next);
  });

  if (studio.activeModel === 'astrolabe') {
    return <PrismCoreModel />;
  }

  return (
    <group
      ref={stageRef}
      position={[0, 0.85, 0]}
      scale={1.04}
      onClick={(e) => {
        e.stopPropagation();
        triggerPulse(1.2);
      }}
      onPointerOver={(e) => {
        e.stopPropagation();
        document.body.style.cursor = 'pointer';
      }}
      onPointerOut={() => {
        document.body.style.cursor = 'auto';
      }}
    >
      <StudioSculpture
        modelId={studio.activeModel}
        materialMode={studio.materialMode}
        exploded={studio.exploded}
        autoRotate={studio.autoRotate}
        primaryColor={palette.primaryLight}
        secondaryColor={palette.secondaryLight}
        rimColor={palette.rimLight}
      />
    </group>
  );
}

function SceneTelemetryReporter() {
  const { gl } = useThree();
  const framesRef = useRef(0);
  const lastReportRef = useRef(performance.now());

  useFrame(() => {
    framesRef.current += 1;
    const now = performance.now();
    const elapsed = now - lastReportRef.current;
    if (elapsed >= 1000) {
      const fps = Math.round((framesRef.current * 1000) / elapsed);
      framesRef.current = 0;
      lastReportRef.current = now;
      getSceneStoreState().updateTelemetry({
        fps: Math.min(240, Math.max(1, fps)),
        drawCalls: gl.info.render.calls,
        triangles: gl.info.render.triangles,
      });
    }
  });

  return null;
}

function OpticalPostFX() {
  const lighting = useSceneStore((s) => s.lighting);
  const offset = useMemo(
    () => new THREE.Vector2(lighting.chromaticAberration, lighting.chromaticAberration * 0.65),
    [lighting.chromaticAberration],
  );

  if (lighting.quality === 'eco') {
    return null;
  }

  // Keep multisampling=0 and standard compositor for rock-solid Chrome ANGLE/D3D11 stability
  return (
    <EffectComposer multisampling={0}>
      <Bloom
        intensity={lighting.bloomIntensity * 0.52}
        luminanceThreshold={1.08}
        luminanceSmoothing={0.34}
        radius={0.58}
        mipmapBlur
        levels={4}
      />
      <ChromaticAberration
        blendFunction={BlendFunction.NORMAL}
        offset={offset}
        radialModulation={true}
        modulationOffset={0.35}
      />
      <Vignette eskil={false} offset={0.22} darkness={0.62} />
      <ToneMapping mode={ToneMappingMode.ACES_FILMIC} />
    </EffectComposer>
  );
}

class WebGLErrorBoundary extends React.Component<
  { children: React.ReactNode },
  { hasError: boolean }
> {
  constructor(props: { children: React.ReactNode }) {
    super(props);
    this.state = { hasError: false };
  }

  static getDerivedStateFromError() {
    return { hasError: true };
  }

  render() {
    if (this.state.hasError) {
      return (
        <div
          className="fixed inset-0 flex items-center justify-center bg-[#060913] text-[#EBF4FF]"
          style={{ zIndex: Z_LAYERS.canvas }}
        >
          <div className="rounded-2xl border border-[#5CE1E6]/30 bg-[#0E1525]/80 px-6 py-4 text-center backdrop-blur-md">
            <p className="font-display text-sm tracking-wider text-[#5CE1E6]">
              OPTICAL FALLBACK MODE
            </p>
            <p className="mt-1 text-xs text-[#EBF4FF]/70">
              当前环境未检测到可用 WebGL 上下文，已切换至轻量化光学背景。
            </p>
          </div>
        </div>
      );
    }
    return this.props.children;
  }
}

export function PrismCanvas() {
  const quality = useSceneStore((s) => s.lighting.quality);
  const setQuality = useSceneStore((s) => s.setQuality);
  const [contextLost, setContextLost] = useState(false);
  const [canvasKey, setCanvasKey] = useState(0);
  const retriesRef = useRef(0);

  // Cap DPR to prevent 4K HiDPI VRAM exhaustion in Chrome ANGLE
  const dpr: [number, number] =
    quality === 'ultra' ? [1, 1.35] : quality === 'balanced' ? [1, 1.15] : [1, 1];

  return (
    <WebGLErrorBoundary>
      <div
        className="fixed inset-0 h-full w-full select-none"
        style={{ zIndex: Z_LAYERS.canvas }}
      >
        {contextLost && (
          <div className="fixed inset-0 z-10 flex flex-col items-center justify-center gap-3 bg-[#060913]/85 text-xs text-[#5CE1E6]">
            <span>正在恢复 WebGL 光学上下文（已切换轻量化渲染模式）…</span>
            <button
              type="button"
              onClick={() => {
                setContextLost(false);
                setCanvasKey((k) => k + 1);
              }}
              className="rounded-lg border border-[#5CE1E6]/50 bg-[#5CE1E6]/15 px-3 py-1.5 text-[11px] text-[#EBF4FF] hover:bg-[#5CE1E6]/25"
            >
              立即重新加载 3D 场景
            </button>
          </div>
        )}
        <Canvas
          key={canvasKey}
          dpr={dpr}
          camera={{ position: [0, 2.2, 9.8], fov: 46, near: 0.1, far: 80 }}
          gl={{
            antialias: false,
            alpha: false,
            stencil: false,
            powerPreference: 'high-performance',
            toneMapping: THREE.ACESFilmicToneMapping,
            toneMappingExposure: 1.06,
          }}
          onCreated={({ gl }) => {
            (
              gl as THREE.WebGLRenderer & { transmissionResolutionScale?: number }
            ).transmissionResolutionScale = 0.5;
            const dom = gl.domElement;
            const onLost = (e: Event) => {
              e.preventDefault();
              setContextLost(true);
              setQuality('eco');
              if (retriesRef.current < 2) {
                retriesRef.current += 1;
                window.setTimeout(() => {
                  setContextLost(false);
                  setCanvasKey((k) => k + 1);
                }, 700);
              }
            };
            const onRestored = () => {
              setContextLost(false);
            };
            dom.addEventListener('webglcontextlost', onLost, false);
            dom.addEventListener('webglcontextrestored', onRestored, false);
          }}
        >
          <Suspense fallback={null}>
            <OpticalLightRig />
            <DesktopCenterpiece />
            <ResonatorStage />
            <DataMonolithCluster />
            <CameraRig />
            <SceneTelemetryReporter />
            <OpticalPostFX />
          </Suspense>
        </Canvas>
      </div>
    </WebGLErrorBoundary>
  );
}
