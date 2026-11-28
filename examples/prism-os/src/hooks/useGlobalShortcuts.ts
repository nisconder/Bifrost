import { useEffect } from 'react';
import { getOSStoreState, getSceneStoreState } from '@/contracts';

export function useGlobalShortcuts(): void {
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.defaultPrevented || e.repeat || e.isComposing) return;
      const os = getOSStoreState();
      if (!os.booted) return;

      // Alt + 1 / 2 / 3 switches spatial workspaces
      if (e.altKey && !e.ctrlKey && !e.metaKey) {
        if (e.key === '1' || e.key === '2' || e.key === '3') {
          e.preventDefault();
          const ws = Number(e.key) as 1 | 2 | 3;
          os.setWorkspace(ws);
          getSceneStoreState().triggerPulse(0.65);
          return;
        }

        if (e.key.toLowerCase() === 'm') {
          e.preventDefault();
          os.toggleMissionControl();
          getSceneStoreState().triggerPulse(0.8);
          return;
        }
      }

      if (e.key === 'Escape' && os.missionControlOpen && !os.spotlightOpen) {
        e.preventDefault();
        os.setMissionControl(false);
      }
    };

    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);
}
