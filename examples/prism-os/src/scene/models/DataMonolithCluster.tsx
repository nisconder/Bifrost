import { useRef } from 'react';
import { useFrame } from '@react-three/fiber';
import * as THREE from 'three';
import { LIGHTING_PRESETS, useOSStore, useSceneStore } from '@/contracts';

interface MonolithSpec {
  id: number;
  angle: number;
  radius: number;
  height: number;
  width: number;
  phase: number;
  useWarmAccent: boolean;
}

const MONOLITHS: MonolithSpec[] = [
  { id: 0, angle: -2.55, radius: 7.4, height: 3.1, width: 0.56, phase: 0.2, useWarmAccent: false },
  { id: 1, angle: -2.02, radius: 8.6, height: 4.2, width: 0.68, phase: 1.4, useWarmAccent: true },
  { id: 2, angle: -1.52, radius: 9.2, height: 3.6, width: 0.62, phase: 2.3, useWarmAccent: false },
  { id: 3, angle: -1.04, radius: 8.4, height: 4.5, width: 0.7, phase: 3.1, useWarmAccent: false },
  { id: 4, angle: -0.56, radius: 7.5, height: 2.9, width: 0.54, phase: 4.5, useWarmAccent: true },
  { id: 5, angle: 0.25, radius: 8.8, height: 3.4, width: 0.58, phase: 5.2, useWarmAccent: false },
];

export function DataMonolithCluster() {
  const lighting = useSceneStore((s) => s.lighting);
  const workspace = useOSStore((s) => s.activeWorkspace);
  const palette = LIGHTING_PRESETS[lighting.preset];

  const groupRef = useRef<THREE.Group>(null);
  const crownRefs = useRef<(THREE.Mesh | null)[]>([]);

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const workspaceYaw = (workspace - 1) * 0.28;

    if (groupRef.current) {
      groupRef.current.rotation.y = THREE.MathUtils.lerp(
        groupRef.current.rotation.y,
        workspaceYaw + Math.sin(t * 0.12) * 0.04,
        delta * 2.2,
      );
    }

    crownRefs.current.forEach((mesh, idx) => {
      if (!mesh) return;
      const spec = MONOLITHS[idx];
      mesh.position.y = spec.height + 0.58 + Math.sin(t * 1.3 + spec.phase) * 0.14;
      mesh.rotation.y = t * 0.6 + spec.phase;
      mesh.rotation.x = Math.sin(t * 0.7 + spec.phase) * 0.25;
    });
  });

  return (
    <group ref={groupRef} position={[0, -2.15, 0]}>
      {MONOLITHS.map((m, idx) => {
        const x = Math.cos(m.angle) * m.radius;
        const z = Math.sin(m.angle) * m.radius;
        const accent = m.useWarmAccent ? palette.rimLight : palette.primaryLight;

        return (
          <group
            key={m.id}
            position={[x, 0, z]}
            rotation={[0, -m.angle + Math.PI / 2, 0]}
          >
            {/* Precision stepped metal base */}
            <mesh position={[0, 0.18, 0]}>
              <boxGeometry args={[m.width * 1.45, 0.36, m.width * 1.45]} />
              <meshStandardMaterial color="#0F172A" metalness={0.9} roughness={0.28} />
            </mesh>

            {/* Anodized titanium twin flanking columns */}
            <mesh position={[-m.width * 0.36, m.height * 0.5 + 0.2, 0]}>
              <boxGeometry args={[m.width * 0.24, m.height, m.width * 0.65]} />
              <meshStandardMaterial color="#182235" metalness={0.88} roughness={0.24} />
            </mesh>
            <mesh position={[m.width * 0.36, m.height * 0.5 + 0.2, 0]}>
              <boxGeometry args={[m.width * 0.24, m.height, m.width * 0.65]} />
              <meshStandardMaterial color="#182235" metalness={0.88} roughness={0.24} />
            </mesh>

            {/* Recessed glowing vertical optical conduit */}
            <mesh position={[0, m.height * 0.5 + 0.2, 0]}>
              <boxGeometry args={[m.width * 0.18, m.height * 0.88, m.width * 0.18]} />
              <meshStandardMaterial
                color={accent}
                emissive={accent}
                emissiveIntensity={1.65}
                toneMapped={false}
              />
            </mesh>

            {/* Translucent glass shroud */}
            <mesh position={[0, m.height * 0.52 + 0.2, 0]}>
              <boxGeometry args={[m.width * 0.72, m.height * 0.94, m.width * 0.84]} />
              <meshPhysicalMaterial
                color={palette.secondaryLight}
                roughness={0.08}
                metalness={0.05}
                transparent
                opacity={0.22}
                clearcoat={1}
              />
            </mesh>

            {/* Hovering crystal crown */}
            <mesh
              ref={(el) => {
                crownRefs.current[idx] = el;
              }}
              position={[0, m.height + 0.58, 0]}
            >
              <octahedronGeometry args={[m.width * 0.38, 0]} />
              <meshStandardMaterial
                color={accent}
                emissive={accent}
                emissiveIntensity={1.9}
                roughness={0.1}
                metalness={0.2}
                toneMapped={false}
              />
            </mesh>
          </group>
        );
      })}
    </group>
  );
}
