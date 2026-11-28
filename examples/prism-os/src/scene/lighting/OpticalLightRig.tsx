import { useEffect, useMemo, useRef } from 'react';
import { useFrame } from '@react-three/fiber';
import { Environment, Lightformer } from '@react-three/drei';
import * as THREE from 'three';
import {
  LIGHTING_PRESETS,
  useSceneStore,
  getSceneStoreState,
} from '@/contracts';
import {
  volumetricBeamFragmentShader,
  volumetricBeamVertexShader,
} from '@/shaders/volumetricBeam.glsl';
import {
  photonicDustFragmentShader,
  photonicDustVertexShader,
} from '@/shaders/photonicDust.glsl';

interface BeamDef {
  position: [number, number, number];
  rotation: [number, number, number];
  radiusTop: number;
  radiusBottom: number;
  height: number;
}

const BEAMS: BeamDef[] = [
  { position: [-1.4, 3.2, -1.2], rotation: [0.22, 0, -0.34], radiusTop: 0.45, radiusBottom: 2.8, height: 11.5 },
  { position: [2.2, 3.6, -2.0], rotation: [0.18, 0.2, 0.38], radiusTop: 0.35, radiusBottom: 2.3, height: 11.8 },
  { position: [0.2, 4.0, -3.4], rotation: [0.34, 0, -0.08], radiusTop: 0.55, radiusBottom: 3.1, height: 12.2 },
];

// Reusable scratch colors — zero per-frame heap allocations
const SCRATCH_BEAM = new THREE.Color();
const SCRATCH_SEC = new THREE.Color();
const SCRATCH_PRIM = new THREE.Color();
const SCRATCH_RIM = new THREE.Color();

export function OpticalLightRig() {
  const lighting = useSceneStore((s) => s.lighting);
  const palette = LIGHTING_PRESETS[lighting.preset];

  const pointerLightRef = useRef<THREE.PointLight>(null);
  const beamMatRefs = useRef<(THREE.ShaderMaterial | null)[]>([]);
  const dustMatRef = useRef<THREE.ShaderMaterial>(null);
  const pulseDecayRef = useRef(0);
  const lastPulseRef = useRef(0);

  const particleCount =
    lighting.quality === 'ultra' ? 720 : lighting.quality === 'balanced' ? 450 : 220;

  const dustGeometry = useMemo(() => {
    const geo = new THREE.BufferGeometry();
    const positions = new Float32Array(particleCount * 3);
    const scales = new Float32Array(particleCount);
    const phases = new Float32Array(particleCount);
    const colorMix = new Float32Array(particleCount * 3);

    for (let i = 0; i < particleCount; i++) {
      const r = 2.4 + Math.pow(Math.random(), 0.72) * 14.5;
      const theta = Math.random() * Math.PI * 2;
      const y = (Math.random() - 0.35) * 9.5;
      positions[i * 3] = Math.cos(theta) * r;
      positions[i * 3 + 1] = y;
      positions[i * 3 + 2] = Math.sin(theta) * r;

      scales[i] = 0.45 + Math.random() * 1.45;
      phases[i] = Math.random() * Math.PI * 2;

      const pick = Math.random();
      if (pick < 0.52) {
        colorMix[i * 3] = 0.9;
        colorMix[i * 3 + 1] = 0.2;
        colorMix[i * 3 + 2] = 0.05;
      } else if (pick < 0.82) {
        colorMix[i * 3] = 0.15;
        colorMix[i * 3 + 1] = 0.85;
        colorMix[i * 3 + 2] = 0.15;
      } else {
        colorMix[i * 3] = 0.1;
        colorMix[i * 3 + 1] = 0.15;
        colorMix[i * 3 + 2] = 0.95;
      }
    }

    geo.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    geo.setAttribute('aScale', new THREE.BufferAttribute(scales, 1));
    geo.setAttribute('aPhase', new THREE.BufferAttribute(phases, 1));
    geo.setAttribute('aColorMix', new THREE.BufferAttribute(colorMix, 3));
    return geo;
  }, [particleCount]);

  useEffect(() => {
    return () => {
      dustGeometry.dispose();
    };
  }, [dustGeometry]);

  const beamUniformsList = useMemo(
    () =>
      BEAMS.map(() => ({
        uTime: { value: 0 },
        uColor: { value: new THREE.Color(palette.beamColor) },
        uSecondaryColor: { value: new THREE.Color(palette.secondaryLight) },
        uDensity: { value: lighting.volumetricDensity },
        uAudioEnergy: { value: 0 },
        uPulse: { value: 0 },
      })),
    [],
  );

  const dustUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uPixelRatio: { value: Math.min(window.devicePixelRatio || 1, 1.35) },
      uPrimaryColor: { value: new THREE.Color(palette.primaryLight) },
      uSecondaryColor: { value: new THREE.Color(palette.secondaryLight) },
      uRimColor: { value: new THREE.Color(palette.rimLight) },
      uAudioBass: { value: 0 },
      uAudioTreble: { value: 0 },
      uPulse: { value: 0 },
    }),
    [],
  );

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const { lighting: liveLighting, audio, pulseNonce } = getSceneStoreState();
    const livePalette = LIGHTING_PRESETS[liveLighting.preset];

    if (pulseNonce !== lastPulseRef.current) {
      lastPulseRef.current = pulseNonce;
      pulseDecayRef.current = 1.0;
    }
    pulseDecayRef.current = THREE.MathUtils.lerp(pulseDecayRef.current, 0, delta * 2.5);

    if (pointerLightRef.current) {
      if (liveLighting.pointerLightEnabled) {
        const tx = state.pointer.x * 5.5;
        const ty = 1.2 + state.pointer.y * 3.4;
        pointerLightRef.current.position.x = THREE.MathUtils.lerp(
          pointerLightRef.current.position.x,
          tx,
          delta * 5,
        );
        pointerLightRef.current.position.y = THREE.MathUtils.lerp(
          pointerLightRef.current.position.y,
          ty,
          delta * 5,
        );
        pointerLightRef.current.intensity = 7.5 + audio.energy * 6 + pulseDecayRef.current * 8;
      } else {
        pointerLightRef.current.intensity = THREE.MathUtils.lerp(
          pointerLightRef.current.intensity,
          0,
          delta * 5,
        );
      }
    }

    SCRATCH_BEAM.set(livePalette.beamColor);
    SCRATCH_SEC.set(livePalette.secondaryLight);
    SCRATCH_PRIM.set(livePalette.primaryLight);
    SCRATCH_RIM.set(livePalette.rimLight);

    beamMatRefs.current.forEach((mat, i) => {
      if (!mat) return;
      mat.uniforms.uTime.value = t + i * 1.7;
      mat.uniforms.uColor.value.lerp(SCRATCH_BEAM, delta * 3.5);
      mat.uniforms.uSecondaryColor.value.lerp(SCRATCH_SEC, delta * 3.5);
      mat.uniforms.uDensity.value = liveLighting.volumetricDensity;
      mat.uniforms.uAudioEnergy.value = audio.energy;
      mat.uniforms.uPulse.value = pulseDecayRef.current;
    });

    if (dustMatRef.current) {
      dustMatRef.current.uniforms.uTime.value = t;
      dustMatRef.current.uniforms.uPrimaryColor.value.lerp(SCRATCH_PRIM, delta * 3.5);
      dustMatRef.current.uniforms.uSecondaryColor.value.lerp(SCRATCH_SEC, delta * 3.5);
      dustMatRef.current.uniforms.uRimColor.value.lerp(SCRATCH_RIM, delta * 3.5);
      dustMatRef.current.uniforms.uAudioBass.value = audio.bass;
      dustMatRef.current.uniforms.uAudioTreble.value = audio.treble;
      dustMatRef.current.uniforms.uPulse.value = pulseDecayRef.current;
    }
  });

  return (
    <>
      <color attach="background" args={[palette.bg]} />
      <fog attach="fog" args={[palette.fog, 11, 30]} />

      {/* Lightweight procedural HDRI cubemap (128px saves 4x VRAM while staying crisp on glass) */}
      <Environment resolution={128} frames={1}>
        <Lightformer
          form="ring"
          intensity={2.6}
          color={palette.primaryLight}
          position={[0, 7, 0]}
          rotation={[Math.PI / 2, 0, 0]}
          scale={8}
        />
        <Lightformer
          form="rect"
          intensity={3.0}
          color={palette.rimLight}
          position={[8, 3, 4]}
          rotation={[0, -Math.PI / 2.5, 0]}
          scale={[6, 2.2, 1]}
        />
        <Lightformer
          form="rect"
          intensity={2.4}
          color={palette.secondaryLight}
          position={[-8, 4, -3]}
          rotation={[0, Math.PI / 2.5, 0]}
          scale={[7, 2.5, 1]}
        />
      </Environment>

      <ambientLight intensity={0.28} color="#B8D0F0" />
      <directionalLight
        position={[6, 10, 6]}
        intensity={2.2}
        color={palette.primaryLight}
      />
      <directionalLight
        position={[-7, 5, -6]}
        intensity={1.7}
        color={palette.rimLight}
      />
      <pointLight
        position={[0, 1.2, 0]}
        intensity={10}
        distance={12}
        decay={2}
        color={palette.secondaryLight}
      />
      <pointLight
        ref={pointerLightRef}
        position={[0, 1.5, 3.8]}
        intensity={7.5}
        distance={14}
        decay={2}
        color={palette.primaryLight}
      />

      {lighting.volumetricDensity > 0.02 &&
        BEAMS.map((beam, idx) => (
          <mesh
            key={idx}
            position={beam.position}
            rotation={beam.rotation}
            renderOrder={3}
          >
            <cylinderGeometry
              args={[beam.radiusTop, beam.radiusBottom, beam.height, 24, 1, true]}
            />
            <shaderMaterial
              ref={(el) => {
                beamMatRefs.current[idx] = el;
              }}
              vertexShader={volumetricBeamVertexShader}
              fragmentShader={volumetricBeamFragmentShader}
              uniforms={beamUniformsList[idx]}
              transparent
              side={THREE.DoubleSide}
              blending={THREE.AdditiveBlending}
              depthWrite={false}
            />
          </mesh>
        ))}

      <points geometry={dustGeometry}>
        <shaderMaterial
          ref={dustMatRef}
          vertexShader={photonicDustVertexShader}
          fragmentShader={photonicDustFragmentShader}
          uniforms={dustUniforms}
          transparent
          blending={THREE.AdditiveBlending}
          depthWrite={false}
        />
      </points>
    </>
  );
}
