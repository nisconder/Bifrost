import { useEffect } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import { Sparkles, X } from 'lucide-react';
import { SPRING_PRESETS, Z_LAYERS, useOSStore } from '@/contracts';

const TONE_ACCENT = {
  info: '#EBF4FF',
  prism: '#5CE1E6',
  amber: '#FFB86C',
  error: '#FB7185',
} as const;

export function NotificationToast() {
  const notifications = useOSStore((s) => s.notifications);
  const dismissNotification = useOSStore((s) => s.dismissNotification);

  useEffect(() => {
    if (notifications.length === 0) return;
    const timers = notifications.map((n) =>
      window.setTimeout(() => dismissNotification(n.id), 4500),
    );
    return () => {
      timers.forEach((t) => window.clearTimeout(t));
    };
  }, [notifications, dismissNotification]);

  return (
    <div
      className="pointer-events-none fixed top-14 right-4 flex w-80 flex-col gap-2.5"
      style={{ zIndex: Z_LAYERS.notifications }}
    >
      <AnimatePresence>
        {notifications.slice(-4).map((item) => {
          const accent = TONE_ACCENT[item.tone];
          return (
            <motion.div
              key={item.id}
              initial={{ opacity: 0, x: 40, scale: 0.94 }}
              animate={{ opacity: 1, x: 0, scale: 1 }}
              exit={{ opacity: 0, x: 48, scale: 0.92 }}
              transition={SPRING_PRESETS.subtle}
              className="prism-glass pointer-events-auto overflow-hidden rounded-xl p-3.5"
              style={{ borderColor: `${accent}55` }}
            >
              <div className="flex items-start justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Sparkles className="h-3.5 w-3.5 shrink-0" style={{ color: accent }} />
                  <p className="font-display text-xs font-semibold text-[#EBF4FF]">
                    {item.title}
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => dismissNotification(item.id)}
                  className="rounded p-0.5 text-[#EBF4FF]/50 hover:bg-white/10 hover:text-[#EBF4FF]"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
              </div>
              <p className="mt-1 text-[11px] leading-relaxed text-[#EBF4FF]/72">
                {item.body}
              </p>
            </motion.div>
          );
        })}
      </AnimatePresence>
    </div>
  );
}
