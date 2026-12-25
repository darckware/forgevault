import { useEffect, useState } from "react";
import { RefreshCw } from "lucide-react";
import { isNewVersionAvailable } from "@/lib/appVersion";

/** Darckware standard top-right toast prompting reload when a new production build is live. */
export function NewVersionBanner() {
  const [available, setAvailable] = useState(false);
  const [dismissed, setDismissed] = useState(false);

  useEffect(() => {
    let active = true;
    let lastCheck = 0;

    const check = async (force = false) => {
      const now = Date.now();
      if (!force && now - lastCheck < 30_000) return;
      lastCheck = now;
      if (await isNewVersionAvailable()) {
        if (active) setAvailable(true);
      }
    };

    const interval = window.setInterval(() => void check(true), 300_000);
    const onVisible = () => {
      if (document.visibilityState === "visible") void check();
    };
    const onFocus = () => void check();

    document.addEventListener("visibilitychange", onVisible);
    window.addEventListener("focus", onFocus);
    return () => {
      active = false;
      window.clearInterval(interval);
      document.removeEventListener("visibilitychange", onVisible);
      window.removeEventListener("focus", onFocus);
    };
  }, []);

  if (!available || dismissed) return null;

  return (
    <div
      role="status"
      aria-live="polite"
      className="fixed right-4 top-4 z-50 flex max-w-sm items-start gap-3 rounded-xl border border-vault-accent-bright/40 bg-vault-bg-deep/95 p-4 text-sm text-slate-100 shadow-vault-glow backdrop-blur"
    >
      <span className="mt-1.5 h-2.5 w-2.5 shrink-0 rounded-full bg-emerald-400" aria-hidden="true" />
      <div className="min-w-0 flex-1 space-y-2">
        <p className="font-semibold text-slate-100">Nova versão disponível</p>
        <p className="text-xs text-slate-400">
          Uma nova versão do ForgeVault está ativa. Recarregue a página para continuar atualizado.
        </p>
        <div className="flex items-center gap-2 pt-1">
          <button
            type="button"
            onClick={() => window.location.reload()}
            className="inline-flex items-center gap-1.5 rounded-lg bg-vault-accent px-3 py-1.5 text-xs font-semibold text-white transition-colors hover:bg-vault-accent-bright"
          >
            <RefreshCw className="h-3.5 w-3.5" />
            Recarregar
          </button>
          <button
            type="button"
            onClick={() => setDismissed(true)}
            className="rounded-lg border border-vault-surface-border px-3 py-1.5 text-xs text-slate-300 transition-colors hover:bg-vault-surface"
          >
            Depois
          </button>
        </div>
      </div>
    </div>
  );
}
