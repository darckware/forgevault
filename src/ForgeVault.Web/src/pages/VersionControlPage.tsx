import { useState } from "react";
import {
  AlertTriangle,
  CheckCircle2,
  Database,
  ExternalLink,
  GitBranch,
  GitCommitHorizontal,
  RefreshCw,
  Server,
  ShieldCheck,
  Tag,
  Terminal,
} from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Spinner } from "@/components/ui/Spinner";
import { useSystemVersion } from "@/hooks/useSystem";
import { isNewVersionAvailable } from "@/lib/appVersion";

function formatBuildDate(iso: string | null | undefined): string {
  if (!iso || iso === "unknown") return "build local";
  const parsed = new Date(iso);
  if (Number.isNaN(parsed.getTime())) return iso;
  return parsed.toLocaleString("pt-BR", {
    day: "2-digit",
    month: "2-digit",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
  });
}

function formatReleaseDate(dateStr: string | null | undefined): string {
  if (!dateStr) return "sem data";
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(dateStr);
  if (!match) return dateStr;
  return `${match[3]}/${match[2]}/${match[1]}`;
}

function sectionBadgeTone(title: string): string {
  const lower = title.toLowerCase();
  if (lower.includes("seguran")) return "border-red-500/35 bg-red-500/15 text-red-300";
  if (lower.includes("adicion")) return "border-emerald-500/35 bg-emerald-500/15 text-emerald-300";
  if (lower.includes("corrig")) return "border-amber-500/35 bg-amber-500/15 text-amber-300";
  return "border-violet-500/35 bg-violet-500/15 text-violet-300";
}

export function VersionControlPage() {
  const { data, isLoading, isError, refetch } = useSystemVersion(true);
  const [checking, setChecking] = useState(false);
  const [bundleUpdateAvailable, setBundleUpdateAvailable] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const [lastCheck, setLastCheck] = useState<string | null>(null);

  const frontendVersion = __APP_VERSION__;
  const backendVersion = data?.appVersion ?? frontendVersion;
  const hasDrift = Boolean(data && data.appVersion !== "unknown" && data.appVersion !== frontendVersion);
  const needsReload = hasDrift || bundleUpdateAvailable;
  const components = data?.components ?? [];
  const changelog = data?.changelog ?? [];

  async function handleCheckUpdates() {
    setChecking(true);
    setNotice(null);
    try {
      const [refetchRes, hasBundleUpdate] = await Promise.all([refetch(), isNewVersionAvailable()]);
      setBundleUpdateAvailable(hasBundleUpdate);
      setLastCheck(new Date().toLocaleTimeString("pt-BR"));
      const srvVersion = refetchRes.data?.appVersion ?? backendVersion;
      if (hasBundleUpdate || (srvVersion !== "unknown" && srvVersion !== frontendVersion)) {
        setNotice("Nova versão detectada em execução no servidor. Recarregue a página para atualizar o painel.");
      } else {
        setNotice(`Tudo sincronizado — API e painel operando em v${srvVersion}.`);
      }
    } finally {
      setChecking(false);
    }
  }

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
        <div>
          <h1 className="flex items-center gap-2.5 text-2xl font-bold tracking-tight text-slate-100">
            <Tag className="h-5 w-5 text-vault-accent-bright" />
            Controle de Versões
          </h1>
          <p className="mt-1 text-sm text-slate-400">
            Governança SemVer do ForgeVault — paridade entre API .NET, painel Web, imagem Docker, migrations EF Core e histórico de releases.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {lastCheck && <span className="text-xs text-slate-500">Checado às {lastCheck}</span>}
          <Button variant="secondary" size="sm" disabled={checking || isLoading} onClick={() => void handleCheckUpdates()}>
            <RefreshCw className={`mr-1.5 h-3.5 w-3.5 ${checking ? "animate-spin" : ""}`} />
            {checking ? "Verificando..." : "Verificar atualização"}
          </Button>
          {needsReload && (
            <Button size="sm" onClick={() => window.location.reload()}>
              Recarregar painel
            </Button>
          )}
        </div>
      </div>

      {isError && (
        <div className="rounded-xl border border-red-500/40 bg-red-950/40 px-4 py-3 text-sm text-red-200">
          Falha ao consultar <code className="font-mono">/api/v1/system/version</code>.
        </div>
      )}

      {notice && (
        <div className="flex items-center gap-2.5 rounded-xl border border-emerald-500/40 bg-emerald-950/40 px-4 py-3 text-sm text-emerald-200">
          <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-400" />
          <span>{notice}</span>
        </div>
      )}

      {needsReload && (
        <div className="flex items-center gap-2.5 rounded-xl border border-amber-500/40 bg-amber-950/40 px-4 py-3 text-sm text-amber-200">
          <AlertTriangle className="h-4 w-4 shrink-0 text-amber-400" />
          <span>
            Divergência detectada: painel em <code className="font-mono">v{frontendVersion}</code> e servidor em{" "}
            <code className="font-mono">v{backendVersion}</code>. Recarregue para sincronizar.
          </span>
        </div>
      )}

      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <div className="rounded-xl border border-vault-surface-border bg-vault-surface/60 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-400">
            <Tag className="h-4 w-4 text-vault-accent-bright" />
            Versão API
          </div>
          <p className="mt-2 font-mono text-2xl font-bold text-slate-100">v{backendVersion}</p>
          <p className="mt-1 text-xs text-slate-500">Release {formatReleaseDate(data?.releaseDate)}</p>
        </div>

        <div className="rounded-xl border border-vault-surface-border bg-vault-surface/60 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-400">
            {needsReload ? (
              <AlertTriangle className="h-4 w-4 text-amber-400" />
            ) : (
              <CheckCircle2 className="h-4 w-4 text-emerald-400" />
            )}
            Painel Web (SPA)
          </div>
          <p className="mt-2 font-mono text-2xl font-bold text-slate-100">v{frontendVersion}</p>
          <p className="mt-1 text-xs text-slate-500">{needsReload ? "Atualização disponível" : "Sincronizado com API"}</p>
        </div>

        <div className="rounded-xl border border-vault-surface-border bg-vault-surface/60 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-400">
            <GitCommitHorizontal className="h-4 w-4 text-sky-400" />
            Commit &amp; Build
          </div>
          <p className="mt-2 truncate font-mono text-xl font-bold text-slate-100">
            {data?.gitCommitUrl ? (
              <a
                href={data.gitCommitUrl}
                target="_blank"
                rel="noreferrer"
                className="inline-flex items-center gap-1.5 text-slate-100 hover:text-vault-accent-bright"
              >
                {data.gitSha}
                <ExternalLink className="h-3.5 w-3.5" />
              </a>
            ) : (
              data?.gitSha ?? "unknown"
            )}
          </p>
          <p className="mt-1 text-xs text-slate-500">{formatBuildDate(data?.buildDate)}</p>
        </div>

        <div className="rounded-xl border border-vault-surface-border bg-vault-surface/60 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-400">
            <Database className="h-4 w-4 text-violet-400" />
            Schema &amp; Migrations
          </div>
          <p className="mt-2 text-2xl font-bold text-slate-100">{data?.migrationsBundledCount ?? "—"} EF</p>
          <p className="mt-1 truncate font-mono text-xs text-slate-500" title={data?.latestMigrationBundled ?? undefined}>
            {data?.latestMigrationBundled ?? "indisponível"}
          </p>
        </div>
      </div>

      <Card
        title="Componentes & Integridade da Implantação"
        actions={
          <span className="inline-flex items-center gap-1.5 text-xs text-slate-400">
            <Server className="h-3.5 w-3.5" />
            {data?.environment ?? "Production"} · {data?.runtimeVersion ?? ".NET 10"}
          </span>
        }
      >
        {isLoading && !components.length ? (
          <Spinner />
        ) : (
          <div className="divide-y divide-vault-surface-border/70">
            {components.map((comp) => (
              <div key={comp.id} className="flex flex-col gap-2 py-3 sm:flex-row sm:items-center sm:justify-between">
                <div className="min-w-0">
                  <p className="text-sm font-semibold text-slate-100">{comp.name}</p>
                  <p className="truncate text-xs text-slate-400">{comp.detail}</p>
                </div>
                <div className="flex shrink-0 items-center gap-3">
                  <span className="font-mono text-xs text-slate-300">{comp.version}</span>
                  <span
                    className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                      comp.status === "operational"
                        ? "border border-emerald-500/35 bg-emerald-500/15 text-emerald-300"
                        : "border border-amber-500/35 bg-amber-500/15 text-amber-300"
                    }`}
                  >
                    {comp.status === "operational" ? "operacional" : "degradado"}
                  </span>
                </div>
              </div>
            ))}
          </div>
        )}
      </Card>

      <Card
        title="Histórico de Releases (CHANGELOG)"
        actions={
          data?.githubRepoUrl ? (
            <a
              href={data.githubRepoUrl}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center gap-1 text-xs font-medium text-vault-accent-bright hover:underline"
            >
              <GitBranch className="h-3.5 w-3.5" />
              GitHub
              <ExternalLink className="h-3 w-3" />
            </a>
          ) : undefined
        }
      >
        {isLoading && !changelog.length ? (
          <Spinner />
        ) : !changelog.length ? (
          <p className="text-sm text-slate-400">Nenhuma release encontrada no CHANGELOG.md.</p>
        ) : (
          <div className="space-y-4">
            {changelog.map((release) => {
              const isCurrent = release.version === backendVersion;
              return (
                <article
                  key={release.version}
                  className={`rounded-xl border p-4 ${
                    isCurrent
                      ? "border-vault-accent-bright/50 bg-vault-surface/80"
                      : "border-vault-surface-border bg-vault-bg-deep/60"
                  }`}
                >
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="flex items-center gap-2">
                      <span className="rounded-full border border-vault-surface-border bg-vault-bg px-2.5 py-0.5 font-mono text-xs font-bold text-slate-100">
                        v{release.version}
                      </span>
                      {isCurrent && (
                        <span className="inline-flex items-center gap-1 rounded-full border border-emerald-500/35 bg-emerald-500/15 px-2.5 py-0.5 text-xs font-semibold text-emerald-300">
                          <ShieldCheck className="h-3 w-3" />
                          Versão em execução
                        </span>
                      )}
                    </div>
                    <span className="font-mono text-xs text-slate-400">{formatReleaseDate(release.date)}</span>
                  </div>
                  <div className="mt-3 space-y-3">
                    {release.sections.map((sec) => (
                      <div key={sec.title} className="space-y-1.5">
                        <span
                          className={`inline-block rounded-full border px-2 py-0.5 text-[11px] font-bold uppercase tracking-wider ${sectionBadgeTone(
                            sec.title,
                          )}`}
                        >
                          {sec.title}
                        </span>
                        <ul className="list-disc space-y-1 pl-5 text-sm text-slate-300">
                          {sec.items.map((item, idx) => (
                            <li key={idx}>{item}</li>
                          ))}
                        </ul>
                      </div>
                    ))}
                  </div>
                </article>
              );
            })}
          </div>
        )}
      </Card>

      <Card
        title="Fluxo Canônico de Nova Release (SemVer)"
        actions={
          <span className="inline-flex items-center gap-1 text-xs text-slate-400">
            <Terminal className="h-3.5 w-3.5" />
            VERSION · package.json · CHANGELOG.md
          </span>
        }
      >
        <div className="grid grid-cols-1 gap-3 lg:grid-cols-3">
          <div className="rounded-lg border border-vault-surface-border bg-vault-bg-deep/70 p-3">
            <p className="text-xs text-slate-400">1. Incrementar versão</p>
            <code className="mt-1 block break-words font-mono text-xs text-slate-200">
              python3 scripts/bump_version.py patch --section Corrigido --note "Descrição"
            </code>
          </div>
          <div className="rounded-lg border border-vault-surface-border bg-vault-bg-deep/70 p-3">
            <p className="text-xs text-slate-400">2. Validar sincronia</p>
            <code className="mt-1 block break-words font-mono text-xs text-slate-200">
              python3 scripts/bump_version.py --check
            </code>
          </div>
          <div className="rounded-lg border border-vault-surface-border bg-vault-bg-deep/70 p-3">
            <p className="text-xs text-slate-400">3. Build de imagem tagueada</p>
            <code className="mt-1 block break-words font-mono text-xs text-slate-200">
              ./deploy/scripts/build.sh
            </code>
          </div>
        </div>
      </Card>
    </div>
  );
}
