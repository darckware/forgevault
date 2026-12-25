import { useEffect, useState } from "react";
import { NavLink } from "react-router-dom";
import {
  Activity,
  BookOpen,
  Building2,
  KeyRound,
  Link2,
  PanelLeftClose,
  PanelLeftOpen,
  Plug,
  ScrollText,
  ShieldCheck,
  Tag,
  Users,
  X,
} from "lucide-react";
import { cn } from "@/lib/cn";
import { BrandLogo } from "@/components/layout/BrandLogo";
import { UserMenu } from "@/components/layout/UserMenu";

const COLLAPSE_STORAGE_KEY = "forgevault-sidebar-collapsed";

// Grouped like ForgeHub's NAV_SECTIONS (components/layout/navSections.ts) — a labeled
// header per section, though without that file's per-section collapse, which isn't worth
// the extra state for a sidebar this short.
const NAV_SECTIONS = [
  {
    label: "General",
    items: [{ to: "/overview", label: "Overview", icon: Activity }],
  },
  {
    label: "Vault",
    items: [{ to: "/organizations", label: "Organizations", icon: Building2 }],
  },
  {
    label: "Identity",
    items: [
      { to: "/users", label: "Users", icon: Users },
      { to: "/service-accounts", label: "Service Accounts", icon: KeyRound },
      { to: "/access", label: "Access & Roles", icon: ShieldCheck },
    ],
  },
  {
    label: "MCP",
    items: [
      { to: "/mcp-servers", label: "MCP Servers", icon: Plug },
      { to: "/mcp-assignments", label: "MCP Assignments", icon: Link2 },
      { to: "/mcp-config", label: "MCP Config", icon: BookOpen },
    ],
  },
  {
    label: "Governance",
    items: [
      { to: "/audit", label: "Audit", icon: ScrollText },
      { to: "/version", label: "Version", icon: Tag },
    ],
  },
];

export interface SidebarProps {
  mobile?: boolean;
  onClose?: () => void;
}

export function Sidebar({ mobile = false, onClose }: SidebarProps) {
  // Same convention as ForgeHub's Sidebar (localStorage-persisted icon-rail toggle), applied
  // to this sidebar's own shape — full-width labeled sections collapse to an icon-only rail.
  // In the mobile slide-over drawer, always render expanded with labels.
  const [collapsedPref, setCollapsedPref] = useState(() => localStorage.getItem(COLLAPSE_STORAGE_KEY) === "1");
  const collapsed = mobile ? false : collapsedPref;

  useEffect(() => {
    if (!mobile) {
      localStorage.setItem(COLLAPSE_STORAGE_KEY, collapsedPref ? "1" : "0");
    }
  }, [collapsedPref, mobile]);

  return (
    <aside
      className={cn(
        "flex h-full shrink-0 flex-col border-r border-vault-surface-border bg-vault-bg-deep transition-[width] duration-200",
        mobile ? "w-full" : collapsed ? "w-[72px]" : "w-64",
      )}
    >
      <div
        className={cn(
          "flex h-14 shrink-0 items-center border-b border-vault-surface-border md:h-16",
          collapsed ? "justify-center px-2" : "justify-between px-4",
        )}
      >
        {collapsed ? (
          // Icon-rail mode: the logo itself is the expand trigger — hover swaps the mark
          // for the expand icon, same affordance ForgeHub's Sidebar uses for its own
          // collapsed logo button.
          <button
            type="button"
            onClick={() => setCollapsedPref(false)}
            aria-label="Expand sidebar"
            className="group relative flex h-10 w-10 items-center justify-center rounded-md hover:bg-vault-surface-dim/60"
          >
            <img src="/forgevault-icon.svg?v=1.1" alt="ForgeVault" className="h-8 w-auto shrink-0 object-contain transition-opacity group-hover:opacity-0" />
            <PanelLeftOpen className="absolute h-4 w-4 text-slate-300 opacity-0 transition-opacity group-hover:opacity-100" />
            <span className="pointer-events-none absolute left-full top-1/2 z-20 ml-2 -translate-y-1/2 whitespace-nowrap rounded-md border border-vault-surface-border bg-vault-bg px-2 py-1 text-xs font-medium text-slate-100 opacity-0 shadow-vault-glow transition-opacity group-hover:opacity-100">
              Expand sidebar
            </span>
          </button>
        ) : (
          <>
            <NavLink to="/overview" onClick={mobile ? onClose : undefined} className="min-w-0 rounded-md">
              <BrandLogo size="md" />
            </NavLink>
            {mobile ? (
              <button
                type="button"
                onClick={onClose}
                aria-label="Close navigation menu"
                title="Close navigation menu"
                className="rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface-dim/60 hover:text-slate-200"
              >
                <X className="h-4 w-4" />
              </button>
            ) : (
              <button
                type="button"
                onClick={() => setCollapsedPref(true)}
                aria-label="Collapse sidebar"
                title="Collapse sidebar"
                className="rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface-dim/60 hover:text-slate-200"
              >
                <PanelLeftClose className="h-4 w-4" />
              </button>
            )}
          </>
        )}
      </div>

      <nav className="flex flex-1 flex-col gap-4 overflow-y-auto px-2 py-3">
        {NAV_SECTIONS.map((section) => (
          <div key={section.label} className="flex flex-col gap-1">
            {!collapsed && <p className="px-3 text-[10px] font-semibold uppercase tracking-wider text-slate-500">{section.label}</p>}
            {section.items.map(({ to, label, icon: Icon }) => (
              <NavLink
                key={to}
                to={to}
                onClick={mobile ? onClose : undefined}
                title={collapsed ? label : undefined}
                className={({ isActive }) =>
                  cn(
                    "flex items-center gap-2 rounded-lg px-3 py-2 text-sm transition-colors",
                    collapsed && "justify-center px-2",
                    isActive
                      ? "bg-vault-surface font-medium text-vault-accent-bright"
                      : "text-slate-400 hover:bg-vault-surface/50 hover:text-slate-200",
                  )
                }
              >
                <Icon className="h-4 w-4 shrink-0" />
                {!collapsed && <span className="truncate">{label}</span>}
              </NavLink>
            ))}
          </div>
        ))}
      </nav>

      <UserMenu collapsed={collapsed} />
      <div className="border-t border-vault-surface-border px-2 py-2">
        <NavLink
          to="/version"
          onClick={mobile ? onClose : undefined}
          title={`ForgeVault v${__APP_VERSION__} — abrir Controle de Versões`}
          className={({ isActive }) =>
            cn(
              "flex items-center justify-center gap-2 rounded-lg border px-2 py-1.5 font-mono text-[11px] transition-colors",
              isActive
                ? "border-vault-accent-bright/60 bg-vault-surface text-vault-accent-bright"
                : "border-vault-surface-border bg-vault-bg/60 text-slate-400 hover:border-vault-accent-bright/40 hover:text-slate-200",
            )
          }
        >
          <span className="h-1.5 w-1.5 shrink-0 rounded-full bg-emerald-400" aria-hidden="true" />
          <span className="truncate">{collapsed ? `v${__APP_VERSION__}` : `ForgeVault v${__APP_VERSION__}`}</span>
        </NavLink>
      </div>
    </aside>
  );
}
