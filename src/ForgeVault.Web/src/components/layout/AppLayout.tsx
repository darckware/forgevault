import { useEffect, useState } from "react";
import { Outlet, useLocation } from "react-router-dom";
import { Menu } from "lucide-react";
import { Sidebar } from "./Sidebar";

// Identity (email/avatar) and account actions (profile, change password, admin, logout)
// live in the Sidebar's bottom UserMenu — on mobile (< md) the sidebar slides over as a
// drawer toggled from a compact top header bar so the main content gets the full width.
export function AppLayout() {
  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);
  const location = useLocation();

  useEffect(() => {
    setMobileMenuOpen(false);
  }, [location.pathname]);

  useEffect(() => {
    if (!mobileMenuOpen) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        setMobileMenuOpen(false);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [mobileMenuOpen]);

  return (
    <div className="flex min-h-dvh flex-col bg-vault-bg text-slate-200 md:h-dvh md:flex-row md:overflow-hidden">
      {/* Mobile top bar */}
      <header className="sticky top-0 z-30 flex h-14 shrink-0 items-center justify-between border-b border-vault-surface-border bg-vault-bg-deep px-4 md:hidden">
        <button
          type="button"
          onClick={() => setMobileMenuOpen(true)}
          aria-label="Open navigation menu"
          aria-expanded={mobileMenuOpen}
          className="rounded-md p-1.5 text-slate-300 transition-colors hover:bg-vault-surface-dim/60 hover:text-slate-100"
        >
          <Menu className="h-5 w-5" />
        </button>
        <div className="flex items-center gap-2">
          <img src="/forgevault-icon.svg" alt="ForgeVault" className="h-6 w-6 shrink-0" />
          <span className="font-heading text-sm font-bold tracking-wide text-slate-100">
            Forge<span className="text-vault-accent-bright">Vault</span>
          </span>
        </div>
        <span className="w-8" aria-hidden="true" />
      </header>

      {/* Desktop & tablet sidebar */}
      <div className="hidden shrink-0 md:flex">
        <Sidebar />
      </div>

      {/* Mobile slide-over drawer */}
      {mobileMenuOpen && (
        <div className="fixed inset-0 z-40 flex md:hidden" role="dialog" aria-modal="true" aria-label="Navigation menu">
          <button
            type="button"
            aria-label="Close navigation menu"
            className="fixed inset-0 bg-vault-bg-deep/75 backdrop-blur-sm"
            onClick={() => setMobileMenuOpen(false)}
          />
          <div className="relative z-10 flex h-full w-64 max-w-[85vw]">
            <Sidebar mobile onClose={() => setMobileMenuOpen(false)} />
          </div>
        </div>
      )}

      <main className="min-w-0 flex-1 overflow-y-auto p-4 sm:p-6">
        <Outlet />
      </main>
    </div>
  );
}
