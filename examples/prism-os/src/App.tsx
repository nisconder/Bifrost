import { PrismCanvas } from '@/scene/PrismCanvas';
import { BootOverlay } from '@/shell/BootOverlay';
import { TopBar } from '@/shell/TopBar';
import { WindowLayer } from '@/shell/WindowLayer';
import { SpatialDock } from '@/shell/SpatialDock';
import { NotificationToast } from '@/shell/NotificationToast';
import { CommandSpotlight } from '@/components/spotlight/CommandSpotlight';
import { renderRegisteredApp } from '@/registry/appRegistry';
import { useGlobalShortcuts } from '@/hooks/useGlobalShortcuts';

export function App() {
  useGlobalShortcuts();

  return (
    <main className="relative h-screen w-screen overflow-hidden bg-[#070A12] text-[#EBF4FF]">
      {/* Real-time 3D Optical Sanctuary Canvas */}
      <PrismCanvas />

      {/* Optical Awakening Boot Sequence */}
      <BootOverlay />

      {/* Optical Glass OS Chrome */}
      <TopBar />
      <WindowLayer renderApp={renderRegisteredApp} />
      <SpatialDock />

      {/* Codex Global Spotlight & Notifications */}
      <CommandSpotlight />
      <NotificationToast />
    </main>
  );
}

export default App;
