import { useMemo, useRef } from 'react';
import { useFrame } from '@react-three/fiber';
import * as THREE from 'three';
import {
  LIGHTING_PRESETS,
  useSceneStore,
  getSceneStoreState,
} from '@/contracts';
import {
  causticFieldFragmentShader,
  causticFieldVertexShader,
} from '@/shaders/causticField.glsl';

const WAVEGUIDE_ANGLES = Array.from({ length: 12 }, (_, i) => (i / 12) * Math.PI * 2);
const PYLON_ANGLES = [Math.PI / 4, (3 * Math.PI) / 4, (5 * Math.PI) / 4, (7 * Math.PI) / 4];

const SCRATCH_PRIMARY = new THREE.Color();
const SCRATCH_SECONDARY = new THREE.Color();
const SCRATCH_RIM = new THREE.Color();

export function ResonatorStage() {
  const lighting = useSceneStore((s) => s.lighting);
  const pulseNonce = useSceneStore((s) => s.pulseNonce);
  const palette = LIGHTING_PRESETS[lighting.preset];

  const causticMatRef = useRef<THREE.ShaderMaterial>(null);
  const beaconsRef = useRef<THREE.Group>(null);
  const pulseProgRef = useRef(1);
  const lastPulseRef = useRef(pulseNonce);

  const causticUniforms = useMemo(
    () => ({
      uTime: { value: 0 },
      uPrimaryColor: { value: new THREE.Color(palette.causticColor) },
      uSecondaryColor: { value: new THREE.Color(palette.secondaryLight) },
      uRimColor: { value: new THREE.Color(palette.rimLight) },
      uDispersion: { value: lighting.prismDispersion },
      uIntensity: { value: 1.0 },
      uPulseProgress: { value: 1.0 },
      uPulseStrength: { value: 0.0 },
      uAudioBass: { value: 0.0 },
    }),
    [],
  );

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const { lighting: liveLighting, audio, pulseNonce: liveNonce } = getSceneStoreState();
    const livePalette = LIGHTING_PRESETS[liveLighting.preset];

    if (liveNonce !== lastPulseRef.current) {
      lastPulseRef.current = liveNonce;
      pulseProgRef.current = 0;
    }

    if (pulseProgRef.current < 1) {
      pulseProgRef.current = Math.min(1, pulseProgRef.current + delta * 0.95);
    }

    if (causticMatRef.current) {
      const u = causticMatRef.current.uniforms;
      u.uTime.value = t;
      SCRATCH_PRIMARY.set(livePalette.causticColor);
      SCRATCH_SECONDARY.set(livePalette.secondaryLight);
      SCRATCH_RIM.set(livePalette.rimLight);
      u.uPrimaryColor.value.lerp(SCRATCH_PRIMARY, delta * 4);
      u.uSecondaryColor.value.lerp(SCRATCH_SECONDARY, delta * 4);
      u.uRimColor.value.lerp(SCRATCH_RIM, delta * 4);
      u.uDispersion.value = liveLighting.prismDispersion;
      u.uIntensity.value = 0.72 + liveLighting.volumetricDensity * 0.35;
      u.uPulseProgress.value = pulseProgRef.current;
      u.uPulseStrength.value = pulseProgRef.current < 1 ? 1.0 : 0.0;
      u.uAudioBass.value = audio.bass;
    }

    if (beaconsRef.current) {
      beaconsRef.current.children.forEach((child, idx) => {
        child.position.y = 0.85 + Math.sin(t * 1.4 + idx * 1.5) * 0.08;
        child.rotation.y = t * 0.8 + idx;
      });
    }
  });

  return (
    <group position={[0, -2.15, 0]}>
      {/* Glossy clearcoated obsidian mirror floor — zero nested FBO recursion so transmission glass never triggers Chrome ANGLE TDR */}
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, -0.02, 0]}>
        <circleGeometry args={[26, 48]} />
        <meshPhysicalMaterial
          color="#060B16"
          metalness={0.86}
          roughness={0.16}
          clearcoat={1.0}
          clearcoatRoughness={0.08}
          envMapIntensity={2.1}
        />
      </mesh>

      <mesh position={[0, 0.06, 0]}>
        <cylinderGeometry args={[3.8, 4.15, 0.14, 48]} />
        <meshStandardMaterial color="#101829" metalness={0.88} roughness={0.26} />
      </mesh>
      <mesh position={[0, 0.17, 0]}>
        <cylinderGeometry args={[2.55, 2.85, 0.1, 48]} />
        <meshStandardMaterial color="#162138" metalness={0.9} roughness={0.22} />
      </mesh>

      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0.14, 0]}>
        <ringGeometry args={[3.72, 3.79, 64]} />
        <meshBasicMaterial color={palette.primaryLight} toneMapped={false} />
      </mesh>
      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0.225, 0]}>
        <ringGeometry args={[2.46, 2.52, 56]} />
        <meshBasicMaterial color={palette.rimLight} toneMapped={false} />
      </mesh>

      {WAVEGUIDE_ANGLES.map((angle, idx) => (
        <group key={idx} rotation={[0, angle, 0]}>
          <mesh position={[3.2, 0.135, 0]}>
            <boxGeometry args={[1.25, 0.03, 0.06]} />
            <meshStandardMaterial color="#23304A" metalness={0.9} roughness={0.25} />
          </mesh>
          <mesh position={[3.2, 0.155, 0]}>
            <boxGeometry args={[1.1, 0.012, 0.018]} />
            <meshBasicMaterial
              color={idx % 3 === 0 ? palette.rimLight : palette.primaryLight}
              toneMapped={false}
            />
          </mesh>
        </group>
      ))}

      {PYLON_ANGLES.map((angle, idx) => {
        const r = 4.35;
        return (
          <group
            key={idx}
            position={[Math.cos(angle) * r, 0, Math.sin(angle) * r]}
            rotation={[0, -angle, 0]}
          >
            <mesh position={[0, 0.34, 0]}>
              <cylinderGeometry args={[0.12, 0.22, 0.68, 6]} />
              <meshStandardMaterial color="#141E33" metalness={0.9} roughness={0.22} />
            </mesh>
            <mesh position={[0, 0.42, 0]}>
              <cylinderGeometry args={[0.15, 0.15, 0.04, 6]} />
              <meshBasicMaterial color={palette.secondaryLight} toneMapped={false} />
            </mesh>
          </group>
        );
      })}

      <group ref={beaconsRef}>
        {PYLON_ANGLES.map((angle, idx) => {
          const r = 4.35;
          return (
            <mesh
              key={idx}
              position={[Math.cos(angle) * r, 0.85, Math.sin(angle) * r]}
            >
              <octahedronGeometry args={[0.11, 0]} />
              <meshStandardMaterial
                color={idx % 2 === 0 ? palette.primaryLight : palette.rimLight}
                emissive={idx % 2 === 0 ? palette.primaryLight : palette.rimLight}
                emissiveIntensity={1.85}
                toneMapped={false}
              />
            </mesh>
          );
        })}
      </group>

      <mesh rotation={[-Math.PI / 2, 0, 0]} position={[0, 0.235, 0]}>
        <planeGeometry args={[9.2, 9.2]} />
        <shaderMaterial
          ref={causticMatRef}
          vertexShader={causticFieldVertexShader}
          fragmentShader={causticFieldFragmentShader}
          uniforms={causticUniforms}
          transparent
          blending={THREE.AdditiveBlending}
          depthWrite={false}
        />
      </mesh>
    </group>
  );
}
