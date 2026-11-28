import { useEffect, useMemo, useRef, useState } from 'react';
import { useFrame } from '@react-three/fiber';
import * as THREE from 'three';
import {
  LIGHTING_PRESETS,
  useSceneStore,
  getSceneStoreState,
} from '@/contracts';

const TICK_ANGLES_24 = Array.from({ length: 24 }, (_, i) => (i / 24) * Math.PI * 2);
const TICK_ANGLES_12 = Array.from({ length: 12 }, (_, i) => (i / 12) * Math.PI * 2);
const LENS_ANGLES_6 = Array.from({ length: 6 }, (_, i) => (i / 6) * Math.PI * 2);

export function PrismCoreModel() {
  const lighting = useSceneStore((s) => s.lighting);
  const studio = useSceneStore((s) => s.studio);
  const pulseNonce = useSceneStore((s) => s.pulseNonce);
  const triggerPulse = useSceneStore((s) => s.triggerPulse);
  const palette = LIGHTING_PRESETS[lighting.preset];

  const rootRef = useRef<THREE.Group>(null);
  const crystalRef = useRef<THREE.Group>(null);
  const innerCoreRef = useRef<THREE.Mesh>(null);
  const outerRingRef = useRef<THREE.Group>(null);
  const midRingRef = useRef<THREE.Group>(null);
  const innerRingRef = useRef<THREE.Group>(null);
  const lensOrbitRef = useRef<THREE.Group>(null);
  const shockwaveRef = useRef<THREE.Mesh>(null);

  const [hovered, setHovered] = useState(false);

  const impulseRef = useRef(0);
  const shockProgressRef = useRef(1);
  const lastSeenPulseRef = useRef(pulseNonce);
  const explodeValRef = useRef(studio.exploded ? 1 : 0);

  const outerEdgesGeo = useMemo(
    () => new THREE.EdgesGeometry(new THREE.OctahedronGeometry(1.16, 0)),
    [],
  );
  const innerEdgesGeo = useMemo(
    () => new THREE.EdgesGeometry(new THREE.OctahedronGeometry(0.82, 0)),
    [],
  );

  useEffect(() => {
    return () => {
      outerEdgesGeo.dispose();
      innerEdgesGeo.dispose();
    };
  }, [outerEdgesGeo, innerEdgesGeo]);

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const {
      audio,
      lighting: liveLighting,
      studio: liveStudio,
      pulseNonce: liveNonce,
    } = getSceneStoreState();

    if (liveNonce !== lastSeenPulseRef.current) {
      lastSeenPulseRef.current = liveNonce;
      impulseRef.current = Math.min(impulseRef.current + 2.8, 5.0);
      shockProgressRef.current = 0;
    }

    impulseRef.current = THREE.MathUtils.lerp(impulseRef.current, 0, delta * 2.4);
    explodeValRef.current = THREE.MathUtils.lerp(
      explodeValRef.current,
      liveStudio.exploded ? 1 : 0,
      delta * 5.2,
    );
    const ex = explodeValRef.current;

    const rotFactor = liveStudio.autoRotate ? 1 : 0.12;
    const speed =
      liveLighting.rotationSpeed *
      rotFactor *
      (1 + impulseRef.current * 0.75 + audio.energy * 0.65);

    if (rootRef.current) {
      rootRef.current.position.y = 0.76 + Math.sin(t * 0.9) * 0.14 + audio.bass * 0.12;
      const targetScale = hovered ? 1.04 : 1.0;
      const s = THREE.MathUtils.lerp(rootRef.current.scale.x, targetScale, delta * 6);
      rootRef.current.scale.setScalar(s);
    }

    if (crystalRef.current) {
      crystalRef.current.rotation.y += delta * 0.35 * speed;
      crystalRef.current.rotation.x = Math.sin(t * 0.45) * 0.22;
      crystalRef.current.rotation.z = Math.cos(t * 0.35) * 0.14;
      crystalRef.current.scale.setScalar(1 + ex * 0.18);
    }

    if (innerCoreRef.current) {
      innerCoreRef.current.rotation.y -= delta * 0.85 * speed;
      innerCoreRef.current.rotation.z += delta * 0.52 * speed;
      const coreScale =
        1 + Math.sin(t * 2.6) * 0.05 + audio.bass * 0.22 + impulseRef.current * 0.04;
      innerCoreRef.current.scale.setScalar(coreScale);
    }

    if (outerRingRef.current) {
      outerRingRef.current.rotation.y += delta * 0.22 * speed;
      outerRingRef.current.rotation.x = 0.42 + Math.sin(t * 0.28) * 0.12;
      outerRingRef.current.scale.setScalar(1 + ex * 0.24);
    }

    if (midRingRef.current) {
      midRingRef.current.rotation.z -= delta * 0.38 * speed;
      midRingRef.current.rotation.y = Math.cos(t * 0.32) * 0.4;
      midRingRef.current.rotation.x = -0.68;
      midRingRef.current.scale.setScalar(1 + ex * 0.16);
      midRingRef.current.position.y = ex * 0.28;
    }

    if (innerRingRef.current) {
      innerRingRef.current.rotation.x += delta * 0.56 * speed;
      innerRingRef.current.rotation.y -= delta * 0.24 * speed;
      innerRingRef.current.scale.setScalar(1 + ex * 0.1);
      innerRingRef.current.position.y = -ex * 0.24;
    }

    if (lensOrbitRef.current) {
      lensOrbitRef.current.rotation.y -= delta * 0.28 * speed;
      lensOrbitRef.current.rotation.z = Math.sin(t * 0.3) * 0.16;
      lensOrbitRef.current.scale.setScalar(1 + ex * 0.36);
    }

    if (shockwaveRef.current) {
      if (shockProgressRef.current < 1) {
        shockProgressRef.current = Math.min(1, shockProgressRef.current + delta * 1.15);
        const p = shockProgressRef.current;
        const ease = 1 - Math.pow(1 - p, 3);
        shockwaveRef.current.visible = true;
        shockwaveRef.current.scale.setScalar(1.0 + ease * 4.8);
        const mat = shockwaveRef.current.material as THREE.MeshBasicMaterial;
        mat.opacity = (1 - p) * 0.65;
      } else {
        shockwaveRef.current.visible = false;
      }
    }
  });

  const mode = studio.materialMode;
  const isWire = mode === 'wireframe';
  const isHolo = mode === 'hologram';
  const isTitanium = mode === 'titanium';

  const ringMetalProps = {
    color: isTitanium ? '#C9A45C' : isWire ? palette.primaryLight : isHolo ? palette.secondaryLight : '#1B2436',
    emissive: isWire ? palette.primaryLight : isHolo ? palette.secondaryLight : '#000000',
    emissiveIntensity: isWire ? 0.85 : isHolo ? 0.5 : 0,
    metalness: isWire || isHolo ? 0.3 : 0.92,
    roughness: isWire || isHolo ? 0.25 : 0.22,
    wireframe: isWire,
    transparent: isHolo,
    opacity: isHolo ? 0.45 : 1,
  };

  const isEco = lighting.quality === 'eco';
  const crystalShellProps =
    mode === 'crystal'
      ? isEco
        ? {
            color: palette.primaryLight,
            roughness: 0.08,
            metalness: 0.15,
            transparent: true,
            opacity: 0.48,
            clearcoat: 1,
            wireframe: false,
          }
        : {
            color: '#EBF4FF',
            transmission: 0.92,
            ior: 1.55 + lighting.prismDispersion * 0.85,
            thickness: 1.65,
            roughness: 0.05,
            metalness: 0.04,
            iridescence: Math.min(1, 0.45 + lighting.prismDispersion * 0.55),
            iridescenceIOR: 1.65,
            clearcoat: 1,
            clearcoatRoughness: 0.04,
            attenuationColor: palette.secondaryLight,
            attenuationDistance: 1.5,
            envMapIntensity: 1.6,
            wireframe: false,
          }
      : mode === 'titanium'
        ? {
            color: '#222F46',
            emissive: '#000000',
            emissiveIntensity: 0,
            roughness: 0.2,
            metalness: 0.96,
            iridescence: 0.15,
            iridescenceIOR: 1.3,
            clearcoat: 0.65,
            clearcoatRoughness: 0.12,
            transparent: false,
            opacity: 1,
            wireframe: false,
          }
        : mode === 'wireframe'
          ? {
              color: palette.primaryLight,
              emissive: palette.primaryLight,
              emissiveIntensity: 1.0,
              roughness: 0.2,
              metalness: 0.4,
              iridescence: 0,
              iridescenceIOR: 1.3,
              clearcoat: 0,
              clearcoatRoughness: 0.5,
              transparent: true,
              opacity: 0.9,
              wireframe: true,
            }
          : {
              color: palette.secondaryLight,
              emissive: palette.primaryLight,
              emissiveIntensity: 0.95,
              roughness: 0.1,
              metalness: 0.15,
              iridescence: 0.8,
              iridescenceIOR: 1.5,
              clearcoat: 0.4,
              clearcoatRoughness: 0.1,
              transparent: true,
              opacity: 0.34,
              wireframe: false,
            };

  return (
    <group
      ref={rootRef}
      key={`prism-core-${mode}`}
      position={[0, 0.76, 0]}
      onClick={(e) => {
        e.stopPropagation();
        triggerPulse(1.2);
      }}
      onPointerOver={(e) => {
        e.stopPropagation();
        setHovered(true);
        document.body.style.cursor = 'pointer';
      }}
      onPointerOut={() => {
        setHovered(false);
        document.body.style.cursor = 'auto';
      }}
    >
      {/* Inner luminous energy nucleus */}
      <mesh ref={innerCoreRef}>
        <icosahedronGeometry args={[0.38, 1]} />
        <meshStandardMaterial
          color={palette.primaryLight}
          emissive={palette.primaryLight}
          emissiveIntensity={1.9}
          roughness={0.12}
          metalness={0.2}
          wireframe={isWire}
          toneMapped={false}
        />
      </mesh>

      {/* Dual-shell refractive dichroic crystal prism */}
      <group ref={crystalRef}>
        <mesh>
          <octahedronGeometry args={[1.16, 0]} />
          <meshPhysicalMaterial {...crystalShellProps} />
        </mesh>

        <lineSegments geometry={outerEdgesGeo}>
          <lineBasicMaterial
            color={palette.primaryLight}
            transparent
            opacity={isWire ? 0.95 : 0.78}
          />
        </lineSegments>

        <mesh rotation={[0, Math.PI / 4, Math.PI / 4]}>
          <octahedronGeometry args={[0.82, 0]} />
          <meshPhysicalMaterial
            color={palette.secondaryLight}
            emissive={isWire ? palette.rimLight : '#000000'}
            emissiveIntensity={isWire ? 0.7 : 0}
            roughness={0.1}
            metalness={0.3}
            transparent
            opacity={isWire ? 0.85 : 0.3}
            clearcoat={1}
            wireframe={isWire}
          />
        </mesh>
        <lineSegments geometry={innerEdgesGeo} rotation={[0, Math.PI / 4, Math.PI / 4]}>
          <lineBasicMaterial
            color={palette.rimLight}
            transparent
            opacity={0.62}
          />
        </lineSegments>
      </group>

      {/* Outer precision titanium gimbal ring with 24 engraved ticks */}
      <group ref={outerRingRef}>
        <mesh>
          <torusGeometry args={[2.16, 0.048, 20, 96]} />
          <meshStandardMaterial {...ringMetalProps} />
        </mesh>
        <mesh>
          <torusGeometry args={[2.09, 0.011, 12, 96]} />
          <meshStandardMaterial
            color={palette.primaryLight}
            emissive={palette.primaryLight}
            emissiveIntensity={1.45}
            wireframe={isWire}
            toneMapped={false}
          />
        </mesh>
        {TICK_ANGLES_24.map((angle, idx) => (
          <group key={idx} rotation={[0, 0, angle]}>
            <mesh position={[2.24, 0, 0]}>
              <boxGeometry args={[idx % 6 === 0 ? 0.14 : 0.07, 0.025, 0.05]} />
              <meshStandardMaterial
                color={idx % 6 === 0 ? palette.rimLight : '#94A3B8'}
                metalness={0.88}
                roughness={0.2}
                emissive={idx % 6 === 0 ? palette.rimLight : '#000000'}
                emissiveIntensity={idx % 6 === 0 ? 0.75 : 0}
                wireframe={isWire}
              />
            </mesh>
          </group>
        ))}
      </group>

      {/* Middle articulated brass & titanium gimbal ring */}
      <group ref={midRingRef}>
        <mesh>
          <torusGeometry args={[1.8, 0.034, 16, 84]} />
          <meshStandardMaterial {...ringMetalProps} />
        </mesh>
        <mesh>
          <torusGeometry args={[1.86, 0.01, 10, 84]} />
          <meshStandardMaterial
            color={palette.rimLight}
            emissive={palette.rimLight}
            emissiveIntensity={1.4}
            wireframe={isWire}
            toneMapped={false}
          />
        </mesh>
        {TICK_ANGLES_12.map((angle, idx) => (
          <mesh
            key={idx}
            position={[Math.cos(angle) * 1.8, Math.sin(angle) * 1.8, 0]}
            rotation={[0, 0, angle]}
          >
            <cylinderGeometry args={[0.022, 0.022, 0.085, 10]} />
            <meshStandardMaterial
              color={isWire ? palette.rimLight : '#C9A45C'}
              metalness={0.94}
              roughness={0.18}
              wireframe={isWire}
            />
          </mesh>
        ))}
      </group>

      {/* Inner fast gyroscopic light ring */}
      <group ref={innerRingRef}>
        <mesh>
          <torusGeometry args={[1.46, 0.02, 14, 72]} />
          <meshStandardMaterial {...ringMetalProps} />
        </mesh>
        <mesh>
          <torusGeometry args={[1.42, 0.008, 10, 72]} />
          <meshStandardMaterial
            color={palette.secondaryLight}
            emissive={palette.secondaryLight}
            emissiveIntensity={1.55}
            wireframe={isWire}
            toneMapped={false}
          />
        </mesh>
      </group>

      {/* 6 Orbiting refractive glass lenses in anodized bezels */}
      <group ref={lensOrbitRef}>
        {LENS_ANGLES_6.map((angle, idx) => {
          const radius = 2.72;
          const x = Math.cos(angle) * radius;
          const z = Math.sin(angle) * radius;
          const y = Math.sin(angle * 2) * 0.32;
          return (
            <group
              key={idx}
              position={[x, y, z]}
              rotation={[0, -angle, Math.PI / 6]}
            >
              <mesh>
                <torusGeometry args={[0.23, 0.026, 12, 28]} />
                <meshStandardMaterial {...ringMetalProps} />
              </mesh>
              <mesh scale={[1, 1, 0.3]}>
                <sphereGeometry args={[0.21, 20, 20]} />
                <meshPhysicalMaterial
                  color={idx % 2 === 0 ? palette.primaryLight : palette.rimLight}
                  roughness={0.08}
                  metalness={0.15}
                  transparent
                  opacity={isWire ? 0.85 : 0.64}
                  clearcoat={1}
                  iridescence={0.85}
                  wireframe={isWire}
                />
              </mesh>
              <mesh position={[0, 0.28, 0]}>
                <octahedronGeometry args={[0.042, 0]} />
                <meshStandardMaterial
                  color={idx % 2 === 0 ? palette.primaryLight : palette.rimLight}
                  emissive={idx % 2 === 0 ? palette.primaryLight : palette.rimLight}
                  emissiveIntensity={1.7}
                  wireframe={isWire}
                  toneMapped={false}
                />
              </mesh>
            </group>
          );
        })}
      </group>

      {/* Expanding optical shockwave ring */}
      <mesh ref={shockwaveRef} rotation={[Math.PI / 2, 0, 0]} visible={false}>
        <ringGeometry args={[0.92, 1.0, 72]} />
        <meshBasicMaterial
          color={palette.primaryLight}
          transparent
          opacity={0}
          side={THREE.DoubleSide}
          blending={THREE.AdditiveBlending}
          depthWrite={false}
        />
      </mesh>
    </group>
  );
}
