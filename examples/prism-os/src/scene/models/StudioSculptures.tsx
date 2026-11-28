import { useEffect, useMemo, useRef } from 'react';
import { useFrame } from '@react-three/fiber';
import * as THREE from 'three';
import type { StudioMaterialMode, StudioModelId } from '@/contracts';

interface StudioSculptureProps {
  modelId: StudioModelId;
  materialMode: StudioMaterialMode;
  exploded: boolean;
  autoRotate: boolean;
  primaryColor: string;
  secondaryColor: string;
  rimColor: string;
}

function getShellMaterialProps(
  mode: StudioMaterialMode,
  primary: string,
  secondary: string,
) {
  switch (mode) {
    case 'crystal':
      return {
        color: '#CFE9FF',
        emissive: primary,
        emissiveIntensity: 0.14,
        roughness: 0.06,
        metalness: 0.18,
        iridescence: 0.95,
        iridescenceIOR: 1.6,
        clearcoat: 1.0,
        clearcoatRoughness: 0.04,
        wireframe: false,
        transparent: true,
        opacity: 0.56,
      };
    case 'titanium':
      return {
        color: '#26344B',
        emissive: '#000000',
        emissiveIntensity: 0,
        roughness: 0.22,
        metalness: 0.96,
        iridescence: 0.12,
        iridescenceIOR: 1.3,
        clearcoat: 0.65,
        clearcoatRoughness: 0.15,
        wireframe: false,
        transparent: false,
        opacity: 1,
      };
    case 'wireframe':
      return {
        color: primary,
        emissive: primary,
        emissiveIntensity: 0.95,
        roughness: 0.2,
        metalness: 0.4,
        iridescence: 0,
        iridescenceIOR: 1.3,
        clearcoat: 0,
        clearcoatRoughness: 0.5,
        wireframe: true,
        transparent: true,
        opacity: 0.9,
      };
    case 'hologram':
      return {
        color: secondary,
        emissive: primary,
        emissiveIntensity: 0.95,
        roughness: 0.1,
        metalness: 0.1,
        iridescence: 0.75,
        iridescenceIOR: 1.5,
        clearcoat: 0.4,
        clearcoatRoughness: 0.1,
        wireframe: false,
        transparent: true,
        opacity: 0.34,
      };
  }
}

const TICKS_24 = Array.from({ length: 24 }, (_, i) => (i / 24) * Math.PI * 2);
const BLADES_12 = Array.from({ length: 12 }, (_, i) => (i / 12) * Math.PI * 2);
const RIBS_12 = Array.from({ length: 12 }, (_, i) => (i / 12) * Math.PI * 2);
const PETALS_8 = Array.from({ length: 8 }, (_, i) => (i / 8) * Math.PI * 2);
const COILS_16 = Array.from({ length: 16 }, (_, i) => (i / 16) * Math.PI * 2);
const STRUTS_4 = [0, Math.PI / 2, Math.PI, (3 * Math.PI) / 2];

export function StudioSculpture({
  modelId,
  materialMode,
  exploded,
  autoRotate,
  primaryColor,
  secondaryColor,
  rimColor,
}: StudioSculptureProps) {
  const rootRef = useRef<THREE.Group>(null);
  const explodeVal = useRef(exploded ? 1 : 0);
  const layerRefs = useRef<(THREE.Group | null)[]>([]);

  useEffect(() => {
    layerRefs.current = [];
  }, [modelId]);

  const vesselEdgesGeo = useMemo(
    () => new THREE.EdgesGeometry(new THREE.DodecahedronGeometry(0.84, 0)),
    [],
  );
  const coreEdgesGeo = useMemo(
    () => new THREE.EdgesGeometry(new THREE.OctahedronGeometry(0.54, 0)),
    [],
  );

  useEffect(() => {
    return () => {
      vesselEdgesGeo.dispose();
      coreEdgesGeo.dispose();
    };
  }, [vesselEdgesGeo, coreEdgesGeo]);

  const shellProps = getShellMaterialProps(materialMode, primaryColor, secondaryColor);
  const isWire = materialMode === 'wireframe';
  const isHolo = materialMode === 'hologram';

  const metalColor =
    materialMode === 'titanium'
      ? '#C9A45C'
      : isWire
        ? primaryColor
        : isHolo
          ? secondaryColor
          : '#1A2436';

  const metalMatProps = {
    color: metalColor,
    emissive: isWire ? primaryColor : isHolo ? secondaryColor : '#000000',
    emissiveIntensity: isWire ? 0.75 : isHolo ? 0.45 : 0,
    metalness: isWire || isHolo ? 0.3 : 0.93,
    roughness: isWire || isHolo ? 0.25 : 0.22,
    wireframe: isWire,
    transparent: isHolo,
    opacity: isHolo ? 0.45 : 1,
  };

  const brassMatProps = {
    color: isWire ? rimColor : '#C9A45C',
    emissive: isWire ? rimColor : isHolo ? primaryColor : '#000000',
    emissiveIntensity: isWire ? 0.7 : isHolo ? 0.45 : 0,
    metalness: isWire || isHolo ? 0.3 : 0.94,
    roughness: 0.2,
    wireframe: isWire,
    transparent: isHolo,
    opacity: isHolo ? 0.52 : 1,
  };

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    explodeVal.current = THREE.MathUtils.lerp(
      explodeVal.current,
      exploded ? 1 : 0,
      delta * 5.6,
    );
    const ex = explodeVal.current;

    if (rootRef.current && autoRotate) {
      rootRef.current.rotation.y += delta * 0.36;
    }

    if (modelId === 'astrolabe') {
      const [base, outer, ecliptic, eq, core, moons] = layerRefs.current;
      if (base) base.position.y = -1.25 - ex * 0.65;
      if (outer) {
        outer.rotation.y = t * 0.22;
        outer.scale.setScalar(1 + ex * 0.18);
      }
      if (ecliptic) {
        ecliptic.rotation.y = -t * 0.32;
        ecliptic.position.y = ex * 0.35;
      }
      if (eq) {
        eq.rotation.y = t * 0.42;
        eq.position.y = -ex * 0.28;
      }
      if (core) {
        core.rotation.y = -t * 0.7;
        core.scale.setScalar(1 + ex * 0.14);
      }
      if (moons) {
        moons.rotation.y = t * 0.55;
        moons.scale.setScalar(1 + ex * 0.42);
      }
    } else if (modelId === 'helios') {
      const [rear, iris, lensA, lensB, frontRing, core] = layerRefs.current;
      if (rear) rear.position.z = -0.78 - ex * 0.95;
      if (iris) {
        iris.position.z = -0.1 - ex * 0.25;
        iris.rotation.z = t * 0.28;
        iris.scale.setScalar(1 + ex * 0.28);
      }
      if (lensA) lensA.position.z = 0.24 + ex * 0.38;
      if (lensB) lensB.position.z = 0.58 + ex * 0.85;
      if (frontRing) frontRing.position.z = 0.88 + ex * 1.28;
      if (core) {
        core.rotation.z = -t * 0.5;
        core.scale.setScalar(1 + Math.sin(t * 2.4) * 0.04);
      }
    } else if (modelId === 'vessel') {
      const [plinth, outerShell, petals, spire, cap] = layerRefs.current;
      if (plinth) plinth.position.y = -1.18 - ex * 0.65;
      if (outerShell) {
        outerShell.rotation.y = t * 0.24;
        outerShell.scale.setScalar(1 + ex * 0.22);
      }
      if (petals) {
        petals.rotation.y = -t * 0.18;
        petals.scale.setScalar(1 + ex * 0.48);
      }
      if (spire) {
        spire.rotation.y = t * 0.65;
        spire.position.y = Math.sin(t * 1.6) * 0.04;
      }
      if (cap) cap.position.y = 1.2 + ex * 0.78;
    } else if (modelId === 'reactor') {
      // Every group keeps upright Y axis — NO accidental 90° vertical tumbling!
      const [coils, upperHalo, lowerHalo, chamber, core] = layerRefs.current;
      if (coils) {
        coils.rotation.y = t * 0.18;
        coils.scale.setScalar(1 + ex * 0.28);
      }
      if (upperHalo) {
        upperHalo.position.y = 0.56 + ex * 0.68;
        upperHalo.rotation.y = -t * 0.48;
      }
      if (lowerHalo) {
        lowerHalo.position.y = -0.56 - ex * 0.68;
        lowerHalo.rotation.y = t * 0.48;
      }
      if (chamber) {
        chamber.rotation.y = -t * 0.35;
      }
      if (core) {
        core.rotation.y = t * 0.9;
        core.scale.setScalar(1 + Math.sin(t * 2.6) * 0.04);
      }
    }
  });

  const matKey = `${modelId}-${materialMode}`;

  return (
    <group ref={rootRef} key={matKey}>
      {/* ================= 1. CHRONOS ASTROLABE ================= */}
      {modelId === 'astrolabe' && (
        <>
          <group ref={(el) => { layerRefs.current[0] = el; }} position={[0, -1.25, 0]}>
            <mesh>
              <cylinderGeometry args={[0.68, 0.9, 0.14, 40]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            <mesh position={[0, 0.14, 0]}>
              <cylinderGeometry args={[0.22, 0.44, 0.16, 28]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
            <mesh position={[0, 0.08, 0]} rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.72, 0.012, 10, 64]} />
              <meshStandardMaterial color={primaryColor} emissive={primaryColor} emissiveIntensity={1.2} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          <group ref={(el) => { layerRefs.current[1] = el; }}>
            <mesh>
              <torusGeometry args={[1.34, 0.042, 18, 96]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            {TICKS_24.map((a, idx) => (
              <mesh
                key={idx}
                position={[Math.cos(a) * 1.41, Math.sin(a) * 1.41, 0]}
                rotation={[0, 0, a]}
              >
                <boxGeometry args={[idx % 6 === 0 ? 0.11 : 0.055, 0.02, 0.036]} />
                <meshStandardMaterial color={idx % 6 === 0 ? rimColor : '#94A3B8'} metalness={0.88} roughness={0.2} wireframe={isWire} />
              </mesh>
            ))}
          </group>

          <group ref={(el) => { layerRefs.current[2] = el; }}>
            <mesh rotation={[0.52, 0, 0.25]}>
              <torusGeometry args={[1.08, 0.032, 16, 80]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
            <mesh rotation={[0.52, 0, 0.25]}>
              <torusGeometry args={[1.03, 0.009, 10, 80]} />
              <meshStandardMaterial color={rimColor} emissive={rimColor} emissiveIntensity={1.25} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          <group ref={(el) => { layerRefs.current[3] = el; }}>
            <mesh rotation={[Math.PI / 2 - 0.25, 0, -0.3]}>
              <torusGeometry args={[0.84, 0.042, 18, 64]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
          </group>

          <group ref={(el) => { layerRefs.current[4] = el; }}>
            <mesh>
              <octahedronGeometry args={[0.54, 0]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
            <lineSegments geometry={coreEdgesGeo}>
              <lineBasicMaterial color={primaryColor} transparent opacity={0.85} />
            </lineSegments>
            <mesh>
              <icosahedronGeometry args={[0.21, 1]} />
              <meshStandardMaterial
                color={primaryColor}
                emissive={primaryColor}
                emissiveIntensity={1.45}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
            <mesh>
              <cylinderGeometry args={[0.015, 0.015, 2.55, 12]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
          </group>

          <group ref={(el) => { layerRefs.current[5] = el; }}>
            {[0, 2.094, 4.188].map((a, i) => (
              <mesh key={i} position={[Math.cos(a) * 1.56, Math.sin(a * 2) * 0.2, Math.sin(a) * 1.56]}>
                <octahedronGeometry args={[0.1, 0]} />
                <meshStandardMaterial
                  color={i === 1 ? rimColor : primaryColor}
                  emissive={i === 1 ? rimColor : primaryColor}
                  emissiveIntensity={1.35}
                  wireframe={isWire}
                  toneMapped={false}
                />
              </mesh>
            ))}
          </group>
        </>
      )}

      {/* ================= 2. HELIOS OPTICAL ENGINE ================= */}
      {modelId === 'helios' && (
        <>
          <group ref={(el) => { layerRefs.current[0] = el; }} position={[0, 0, -0.78]}>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <cylinderGeometry args={[0.84, 0.72, 0.78, 36]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            {/* Precision fluted barrel ribs */}
            {RIBS_12.map((a, idx) => (
              <mesh
                key={idx}
                position={[Math.cos(a) * 0.82, Math.sin(a) * 0.82, 0]}
                rotation={[0, 0, a]}
              >
                <boxGeometry args={[0.055, 0.04, 0.68]} />
                <meshStandardMaterial {...brassMatProps} />
              </mesh>
            ))}
            <mesh position={[0, 0, -0.4]}>
              <torusGeometry args={[0.64, 0.018, 12, 56]} />
              <meshStandardMaterial color={rimColor} emissive={rimColor} emissiveIntensity={1.3} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* 12 Precision mechanical iris shutter blades */}
          <group ref={(el) => { layerRefs.current[1] = el; }} position={[0, 0, -0.1]}>
            {BLADES_12.map((a, idx) => (
              <group key={idx} rotation={[0, 0, a]}>
                <mesh position={[0.7, 0.14, 0]} rotation={[0, 0, -0.52]}>
                  <boxGeometry args={[0.58, 0.13, 0.04]} />
                  <meshStandardMaterial {...metalMatProps} />
                </mesh>
                <mesh position={[0.96, 0.02, 0.035]}>
                  <cylinderGeometry args={[0.026, 0.026, 0.06, 10]} />
                  <meshStandardMaterial {...brassMatProps} />
                </mesh>
              </group>
            ))}
          </group>

          {/* Multi-coated convex optical lens element A */}
          <group ref={(el) => { layerRefs.current[2] = el; }} position={[0, 0, 0.24]}>
            <mesh scale={[1, 1, 0.22]}>
              <sphereGeometry args={[0.78, 32, 32]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
            <mesh>
              <torusGeometry args={[0.82, 0.04, 16, 64]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
          </group>

          {/* Multi-coated convex optical lens element B */}
          <group ref={(el) => { layerRefs.current[3] = el; }} position={[0, 0, 0.58]}>
            <mesh scale={[1, 1, 0.19]}>
              <sphereGeometry args={[0.64, 28, 28]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
            <mesh>
              <torusGeometry args={[0.68, 0.032, 14, 56]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
          </group>

          {/* Front focusing crown ring */}
          <group ref={(el) => { layerRefs.current[4] = el; }} position={[0, 0, 0.88]}>
            <mesh>
              <torusGeometry args={[1.0, 0.052, 18, 72]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            <mesh>
              <torusGeometry args={[0.93, 0.011, 10, 72]} />
              <meshStandardMaterial color={primaryColor} emissive={primaryColor} emissiveIntensity={1.35} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* Warm optical tungsten emitter core */}
          <group ref={(el) => { layerRefs.current[5] = el; }} position={[0, 0, -0.32]}>
            <mesh>
              <octahedronGeometry args={[0.3, 0]} />
              <meshStandardMaterial
                color={rimColor}
                emissive={rimColor}
                emissiveIntensity={1.5}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
          </group>
        </>
      )}

      {/* ================= 3. ORIGAMI CRYSTAL VESSEL ================= */}
      {modelId === 'vessel' && (
        <>
          <group ref={(el) => { layerRefs.current[0] = el; }} position={[0, -1.18, 0]}>
            <mesh>
              <cylinderGeometry args={[0.62, 0.86, 0.18, 8]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            <mesh position={[0, 0.11, 0]} rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.6, 0.014, 10, 48]} />
              <meshStandardMaterial color={primaryColor} emissive={primaryColor} emissiveIntensity={1.3} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* Faceted crystal vessel body with sharp glowing geometric edges */}
          <group ref={(el) => { layerRefs.current[1] = el; }}>
            <mesh scale={[1, 1.32, 1]}>
              <dodecahedronGeometry args={[0.84, 0]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
            <lineSegments geometry={vesselEdgesGeo} scale={[1, 1.32, 1]}>
              <lineBasicMaterial color={primaryColor} transparent opacity={0.78} />
            </lineSegments>
          </group>

          {/* 8 Sculpted floating origami crystal lotus fins */}
          <group ref={(el) => { layerRefs.current[2] = el; }}>
            {PETALS_8.map((a, i) => (
              <group key={i} rotation={[0, a, 0]}>
                <mesh
                  position={[1.1, 0, 0]}
                  rotation={[0, 0, -0.26]}
                  scale={[0.16, 0.92, 0.34]}
                >
                  <octahedronGeometry args={[0.56, 0]} />
                  <meshPhysicalMaterial {...shellProps} />
                </mesh>
                <mesh position={[1.02, -0.45, 0]}>
                  <boxGeometry args={[0.08, 0.03, 0.08]} />
                  <meshStandardMaterial {...brassMatProps} />
                </mesh>
              </group>
            ))}
          </group>

          {/* Inner suspended crystal light spire & precision energy rings */}
          <group ref={(el) => { layerRefs.current[3] = el; }}>
            <mesh>
              <octahedronGeometry args={[0.3, 0]} />
              <meshStandardMaterial
                color={secondaryColor}
                emissive={primaryColor}
                emissiveIntensity={1.45}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.48, 0.012, 10, 56]} />
              <meshStandardMaterial color={rimColor} emissive={rimColor} emissiveIntensity={1.25} wireframe={isWire} toneMapped={false} />
            </mesh>
            <mesh rotation={[Math.PI / 2 + 0.55, 0, 0]}>
              <torusGeometry args={[0.56, 0.009, 10, 56]} />
              <meshStandardMaterial color={primaryColor} emissive={primaryColor} emissiveIntensity={1.2} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* Architectural brass & crystal apex spire */}
          <group ref={(el) => { layerRefs.current[4] = el; }} position={[0, 1.2, 0]}>
            <mesh>
              <coneGeometry args={[0.36, 0.48, 8]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
            <mesh position={[0, 0.38, 0]}>
              <octahedronGeometry args={[0.12, 0]} />
              <meshStandardMaterial
                color={primaryColor}
                emissive={primaryColor}
                emissiveIntensity={1.5}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
          </group>
        </>
      )}

      {/* ================= 4. QUANTUM TORUS REACTOR (Precision Tokamak) ================= */}
      {modelId === 'reactor' && (
        <>
          {/* 16 Radially arrayed superconducting C-frame magnet coils */}
          <group ref={(el) => { layerRefs.current[0] = el; }}>
            {COILS_16.map((a, idx) => (
              <group
                key={idx}
                position={[Math.cos(a) * 1.02, 0, Math.sin(a) * 1.02]}
                rotation={[0, -a, 0]}
              >
                <mesh>
                  <torusGeometry args={[0.32, 0.044, 14, 32]} />
                  <meshStandardMaterial {...metalMatProps} />
                </mesh>
                <mesh>
                  <torusGeometry args={[0.275, 0.009, 10, 28]} />
                  <meshStandardMaterial
                    color={idx % 4 === 0 ? rimColor : primaryColor}
                    emissive={idx % 4 === 0 ? rimColor : primaryColor}
                    emissiveIntensity={1.25}
                    wireframe={isWire}
                    toneMapped={false}
                  />
                </mesh>
              </group>
            ))}
          </group>

          {/* Upper horizontal magnetic containment crown (mesh rotated X=90°, group stays upright!) */}
          <group ref={(el) => { layerRefs.current[1] = el; }} position={[0, 0.56, 0]}>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[1.08, 0.032, 16, 72]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.84, 0.01, 10, 64]} />
              <meshStandardMaterial color={primaryColor} emissive={primaryColor} emissiveIntensity={1.25} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* Lower horizontal magnetic containment crown */}
          <group ref={(el) => { layerRefs.current[2] = el; }} position={[0, -0.56, 0]}>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[1.08, 0.032, 16, 72]} />
              <meshStandardMaterial {...brassMatProps} />
            </mesh>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.84, 0.01, 10, 64]} />
              <meshStandardMaterial color={secondaryColor} emissive={secondaryColor} emissiveIntensity={1.2} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>

          {/* Horizontal translucent vacuum chamber & neatly contained glowing plasma ring */}
          <group ref={(el) => { layerRefs.current[3] = el; }}>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[1.02, 0.2, 24, 72]} />
              <meshPhysicalMaterial {...shellProps} />
            </mesh>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[1.02, 0.048, 16, 72]} />
              <meshStandardMaterial
                color={primaryColor}
                emissive={primaryColor}
                emissiveIntensity={1.4}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
            {/* 4 Precision titanium vertical support pylons */}
            {STRUTS_4.map((a, idx) => (
              <mesh key={idx} position={[Math.cos(a) * 0.52, 0, Math.sin(a) * 0.52]}>
                <cylinderGeometry args={[0.025, 0.032, 1.12, 12]} />
                <meshStandardMaterial {...metalMatProps} />
              </mesh>
            ))}
          </group>

          {/* Central magnetic stabilizer core & amber singularity */}
          <group ref={(el) => { layerRefs.current[4] = el; }}>
            <mesh>
              <cylinderGeometry args={[0.14, 0.14, 1.24, 24]} />
              <meshStandardMaterial {...metalMatProps} />
            </mesh>
            <mesh>
              <icosahedronGeometry args={[0.3, 2]} />
              <meshStandardMaterial
                color={rimColor}
                emissive={rimColor}
                emissiveIntensity={1.45}
                wireframe={isWire}
                toneMapped={false}
              />
            </mesh>
            <mesh rotation={[Math.PI / 2, 0, 0]}>
              <torusGeometry args={[0.42, 0.012, 10, 48]} />
              <meshStandardMaterial color={rimColor} emissive={rimColor} emissiveIntensity={1.3} wireframe={isWire} toneMapped={false} />
            </mesh>
          </group>
        </>
      )}
    </group>
  );
}
