import { useRef } from 'react';
import { useFrame, useThree } from '@react-three/fiber';
import * as THREE from 'three';
import { getOSStoreState, getSceneStoreState } from '@/contracts';

const TARGET_POS = new THREE.Vector3();
const TARGET_LOOK = new THREE.Vector3();
const CURRENT_LOOK = new THREE.Vector3(0, 0.45, 0);

export function CameraRig() {
  const { camera } = useThree();
  const orbitAngleRef = useRef(0);

  useFrame((state, rawDelta) => {
    const delta = Math.min(rawDelta, 0.05);
    const t = state.clock.elapsedTime;
    const os = getOSStoreState();
    const scene = getSceneStoreState();

    const preset = os.missionControlOpen
      ? 'mission'
      : !os.booted
        ? 'boot'
        : scene.lighting.cameraPreset;

    const workspaceOffsetX = (os.activeWorkspace - 2) * 1.15;
    const pointerX = state.pointer.x * 0.55;
    const pointerY = state.pointer.y * 0.32;

    switch (preset) {
      case 'boot': {
        const angle = t * 0.14;
        TARGET_POS.set(
          Math.sin(angle) * 9.8,
          2.2 + Math.sin(t * 0.3) * 0.4,
          Math.cos(angle) * 9.8,
        );
        TARGET_LOOK.set(0, 0.55, 0);
        break;
      }
      case 'mission': {
        TARGET_POS.set(workspaceOffsetX * 0.5 + pointerX * 0.8, 3.6 + pointerY * 0.5, 11.4);
        TARGET_LOOK.set(0, 0.2, 0);
        break;
      }
      case 'studio': {
        TARGET_POS.set(2.8 + pointerX * 0.6, 1.35 + pointerY * 0.4, 5.4);
        TARGET_LOOK.set(0, 0.65, 0);
        break;
      }
      case 'orbit': {
        orbitAngleRef.current += delta * 0.26 * Math.max(0.3, scene.lighting.rotationSpeed);
        TARGET_POS.set(
          Math.sin(orbitAngleRef.current) * 8.2,
          1.85 + Math.sin(t * 0.4) * 0.35,
          Math.cos(orbitAngleRef.current) * 8.2,
        );
        TARGET_LOOK.set(0, 0.45, 0);
        break;
      }
      case 'desktop':
      default: {
        TARGET_POS.set(
          workspaceOffsetX + pointerX,
          1.45 + pointerY,
          7.8,
        );
        TARGET_LOOK.set(workspaceOffsetX * 0.25, 0.45, 0);
        break;
      }
    }

    const damping = preset === 'mission' ? 3.2 : 2.6;
    camera.position.lerp(TARGET_POS, 1 - Math.exp(-damping * delta));
    CURRENT_LOOK.lerp(TARGET_LOOK, 1 - Math.exp(-damping * delta));
    camera.lookAt(CURRENT_LOOK);
  });

  return null;
}
