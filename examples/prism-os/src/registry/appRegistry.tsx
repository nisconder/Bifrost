import React from 'react';
import type { AppId, AppWindowProps } from '@/contracts';
import { Studio3DApp } from '@/apps/studio3d/Studio3DApp';
import { LightingCenterApp } from '@/apps/lighting/LightingCenterApp';
import { SonicApp } from '@/apps/sonic/SonicApp';
import { AboutApp } from '@/apps/about/AboutApp';
import { TerminalApp } from '@/apps/terminal/TerminalApp';
import { FileExplorerApp } from '@/apps/files/FileExplorerApp';
import { SystemMonitorApp } from '@/apps/monitor/SystemMonitorApp';

const APP_COMPONENTS: Record<AppId, React.ComponentType<AppWindowProps>> = {
  studio3d: Studio3DApp,
  lighting: LightingCenterApp,
  sonic: SonicApp,
  terminal: TerminalApp,
  files: FileExplorerApp,
  monitor: SystemMonitorApp,
  about: AboutApp,
};

export function renderRegisteredApp(
  appId: AppId,
  props: AppWindowProps,
): React.ReactNode {
  const Component = APP_COMPONENTS[appId];
  return Component ? <Component {...props} /> : null;
}
