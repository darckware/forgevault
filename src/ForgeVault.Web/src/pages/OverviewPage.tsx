import { useEffect, useMemo, useState } from "react";
import { Link } from "react-router-dom";
import { Activity, AlertTriangle, ArrowUpRight, Database, KeyRound, Search, ShieldCheck, ShieldOff } from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Badge } from "@/components/ui/Badge";
import { Button } from "@/components/ui/Button";
import { Input } from "@/components/ui/Input";
import { MonoId } from "@/components/ui/MonoId";
import { Pagination } from "@/components/ui/Pagination";
import { Spinner } from "@/components/ui/Spinner";
import { EmptyState } from "@/components/ui/EmptyState";
import { formatDateTime } from "@/lib/format";
import { useHealthLive, useHealthReady, useSystemStats } from "@/hooks/useSystemStats";
import { isRecentlyActive, useAgentActivity } from "@/hooks/useAgentActivity";
import { useAudit } from "@/hooks/useAudit";
import { useAllSecrets } from "@/hooks/useSecrets";

function StatusDot({ ok }: { ok: boolean | undefined }) {
  return (
    <span
      className={`inline-block h-2.5 w-2.5 rounded-full ${
        ok === undefined ? "bg-slate-600" : ok ? "bg-forge-cyan shadow-vault-glow" : "bg-vault-danger"
      }`}
    />
  );
}

function SystemHealthCard() {
  const { data: live } = useHealthLive();
  const { data: ready } = useHealthReady();
  const { data: stats, isLoading } = useSystemStats();

  return (
    <Card title="Saúde do sistema">
      <div className="mb-4 flex flex-wrap gap-6">
        <div className="flex items-center gap-2">
          <StatusDot ok={live?.status === "ok"} />
          <span className="text-sm text-slate-300">API</span>
        </div>
        <div className="flex items-center gap-2">
          <StatusDot ok={ready?.dependencies?.postgres === "ok"} />
          <span className="text-sm text-slate-300">Postgres</span>
        </div>
      </div>

      {isLoading ? (
        <Spinner />
      ) : stats ? (
        <>
          <div className="grid grid-cols-2 gap-3 sm:gap-4 lg:grid-cols-4">
            {[
              { label: "Organizations", value: stats.organizationCount },
              { label: "Projects", value: stats.projectCount },
              { label: "Environments", value: stats.environmentCount },
              { label: "Secrets ativos", value: `${stats.activeSecretCount}/${stats.secretCount}` },
            ].map((item) => (
              <div key={item.label} className="min-w-0 rounded-lg border border-vault-surface-border/60 bg-vault-bg/70 p-3">
                <div className="truncate font-heading text-xl font-semibold tabular-nums text-vault-accent-bright sm:text-2xl">
                  {item.value}
                </div>
                <div className="truncate text-xs text-slate-500">{item.label}</div>
              </div>
            ))}
          </div>

          {stats.expiringSoon.length > 0 && (
            <div className="mt-4 rounded-md border border-vault-warning/40 bg-vault-warning/10 p-3">
              <div className="mb-1 flex items-center gap-1.5 text-sm font-medium text-amber-800 dark:text-amber-200">
                <AlertTriangle className="h-4 w-4" />
                {stats.expiringSoon.length} secret(s) expirando nos próximos 7 dias
              </div>
              <ul className="flex flex-col gap-1">
                {stats.expiringSoon.map((s) => (
                  <li key={s.id} className="text-xs text-amber-700 dark:text-amber-100">
                    <MonoId value={s.name} truncate={false} copyable={false} /> — expira em {formatDateTime(s.expiresAt)}
                  </li>
                ))}
              </ul>
            </div>
          )}
        </>
      ) : null}
    </Card>
  );
}

const AGENTS_PAGE_SIZE = 6;
const RECENT_ACTIVITY_PAGE_SIZE = 8;
const QUICK_SECRETS_PAGE_SIZE = 6;

function QuickSecretsCard() {
  const { data: secrets, isLoading } = useAllSecrets();
  const [search, setSearch] = useState("");
  const [page, setPage] = useState(1);

  const filtered = useMemo(() => {
    if (!secrets) return [];
    const q = search.trim().toLowerCase();
    if (!q) return secrets;
    return secrets.filter(
      (s) =>
        s.name.toLowerCase().includes(q) ||
        (s.provider?.toLowerCase().includes(q) ?? false) ||
        s.type.toLowerCase().includes(q),
    );
  }, [secrets, search]);

  const totalPages = Math.max(1, Math.ceil(filtered.length / QUICK_SECRETS_PAGE_SIZE));
  const safePage = Math.min(page, totalPages);

  useEffect(() => {
    if (page > totalPages) {
      setPage(totalPages);
    }
  }, [page, totalPages]);

  const visible = filtered.slice((safePage - 1) * QUICK_SECRETS_PAGE_SIZE, safePage * QUICK_SECRETS_PAGE_SIZE);

  return (
    <Card
      title="Acesso rápido às credenciais"
      actions={
        <Link to="/organizations">
          <Button variant="secondary" size="sm">
            Gerenciar estrutura
            <ArrowUpRight className="h-3.5 w-3.5" />
          </Button>
        </Link>
      }
    >
      <p className="mb-3 text-xs text-slate-500">
        Credenciais acessíveis pela sua conta. Clique em uma credencial para visualizar, copiar, rotacionar ou revogar com auditoria.
      </p>

      {secrets && secrets.length > 0 && (
        <div className="mb-3 max-w-sm">
          <Input
            label="Buscar credencial"
            placeholder="Nome, provedor ou tipo..."
            leadingIcon={<Search className="h-4 w-4" />}
            value={search}
            onChange={(e) => {
              setSearch(e.target.value);
              setPage(1);
            }}
          />
        </div>
      )}

      {isLoading ? (
        <Spinner />
      ) : !secrets || secrets.length === 0 ? (
        <EmptyState message="Nenhuma credencial cadastrada ainda. Crie uma Organization, Project e Environment para armazenar suas credenciais." />
      ) : filtered.length === 0 ? (
        <EmptyState message="Nenhuma credencial corresponde à busca." />
      ) : (
        <>
          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
            {visible.map((s) => (
              <Link
                key={s.id}
                to={`/secrets/${s.id}`}
                className="group flex items-center justify-between gap-3 rounded-lg border border-vault-surface-border/60 bg-vault-bg/70 px-3.5 py-2.5 transition-colors hover:border-forge-cyan/50 hover:bg-vault-surface/50"
              >
                <div className="flex min-w-0 items-center gap-2.5">
                  <div className="flex h-8 w-8 shrink-0 items-center justify-center rounded-md border border-vault-surface-border bg-vault-surface-dim text-vault-accent-bright">
                    <KeyRound className="h-4 w-4" />
                  </div>
                  <div className="min-w-0">
                    <p className="truncate font-mono text-sm font-medium text-slate-100 group-hover:text-forge-cyan">
                      {s.name}
                    </p>
                    <p className="truncate text-xs text-slate-500">
                      {[s.provider, s.type, `v${s.currentVersion}`].filter(Boolean).join(" · ")}
                    </p>
                  </div>
                </div>
                <div className="flex shrink-0 items-center gap-2">
                  <Badge tone={s.status === "Active" ? "success" : "danger"}>{s.status}</Badge>
                  <ArrowUpRight className="h-4 w-4 text-slate-500 transition-transform group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-forge-cyan" />
                </div>
              </Link>
            ))}
          </div>
          <Pagination
            page={safePage}
            pageSize={QUICK_SECRETS_PAGE_SIZE}
            total={filtered.length}
            onPageChange={setPage}
          />
        </>
      )}
    </Card>
  );
}

function AgentActivityCard() {
  const { activities, isLoading } = useAgentActivity();
  const [page, setPage] = useState(1);

  const totalPages = Math.max(1, Math.ceil(activities.length / AGENTS_PAGE_SIZE));
  const safePage = Math.min(page, totalPages);

  useEffect(() => {
    if (page > totalPages) {
      setPage(totalPages);
    }
  }, [page, totalPages]);

  const visibleActivities = activities.slice((safePage - 1) * AGENTS_PAGE_SIZE, safePage * AGENTS_PAGE_SIZE);

  return (
    <Card title="Atividade dos agentes">
      <p className="mb-3 text-xs text-slate-500">
        "Ativo" = usou seu token do ForgeVault nos últimos 15 minutos — não é o status do gateway do Hermes, é a
        própria trilha de auditoria do ForgeVault.
      </p>
      {isLoading ? (
        <Spinner />
      ) : activities.length === 0 ? (
        <EmptyState message="Nenhum Service Account cadastrado ainda." />
      ) : (
        <>
          <div className="flex flex-col gap-2">
            {visibleActivities.map(({ serviceAccount, lastAction, lastSeenAt }) => {
              const active = isRecentlyActive(lastSeenAt);
              return (
                <div
                  key={serviceAccount.id}
                  className="flex flex-col gap-1.5 rounded-lg border border-vault-surface-border/50 bg-vault-bg/60 px-3 py-2 sm:flex-row sm:items-center sm:justify-between sm:gap-3"
                >
                  <div className="flex min-w-0 items-center gap-2">
                    {active ? (
                      <ShieldCheck className="h-4 w-4 shrink-0 text-vault-accent-bright" />
                    ) : (
                      <ShieldOff className="h-4 w-4 shrink-0 text-slate-600" />
                    )}
                    <span className="truncate text-sm text-slate-200">{serviceAccount.name}</span>
                  </div>
                  <div className="flex flex-wrap items-center gap-2 text-xs text-slate-500 sm:shrink-0">
                    {lastAction && <Badge tone={active ? "success" : "neutral"}>{lastAction}</Badge>}
                    <span className="whitespace-nowrap">{lastSeenAt ? formatDateTime(lastSeenAt) : "sem atividade"}</span>
                  </div>
                </div>
              );
            })}
          </div>
          <Pagination
            page={safePage}
            pageSize={AGENTS_PAGE_SIZE}
            total={activities.length}
            onPageChange={setPage}
          />
        </>
      )}
    </Card>
  );
}

function LiveActivityFeed() {
  const [page, setPage] = useState(1);
  const { data, isLoading } = useAudit({ page, pageSize: RECENT_ACTIVITY_PAGE_SIZE }, { refetchInterval: 10_000 });

  return (
    <Card
      title="Atividade recente"
      actions={
        <span className="flex items-center gap-1.5 text-xs text-slate-500">
          <Activity className="h-3.5 w-3.5 animate-pulse text-vault-accent" />
          atualiza a cada 10s
        </span>
      }
    >
      {isLoading ? (
        <Spinner />
      ) : !data || data.items.length === 0 ? (
        <EmptyState message="Nenhum evento de auditoria ainda." />
      ) : (
        <>
          <div className="flex flex-col gap-1.5">
            {data.items.map((item) => (
              <div
                key={item.id}
                className="flex flex-col gap-1 border-b border-vault-surface-border/40 py-2 text-sm last:border-0 sm:flex-row sm:items-center sm:justify-between sm:gap-3"
              >
                <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1">
                  <Database className="h-3.5 w-3.5 shrink-0 text-slate-600" />
                  <span className="font-mono text-xs text-vault-accent-bright">{item.action}</span>
                  <span className="text-xs text-slate-500">{item.resourceType}</span>
                  <MonoId value={item.resourceId} />
                </div>
                <span className="shrink-0 text-xs text-slate-500">{formatDateTime(item.timestamp)}</span>
              </div>
            ))}
          </div>
          <Pagination
            page={page}
            pageSize={RECENT_ACTIVITY_PAGE_SIZE}
            total={data.total}
            onPageChange={setPage}
          />
        </>
      )}
    </Card>
  );
}

export function OverviewPage() {
  return (
    <div className="flex flex-col gap-6">
      <SystemHealthCard />
      <QuickSecretsCard />
      <div className="grid grid-cols-1 gap-6 lg:grid-cols-2">
        <AgentActivityCard />
        <LiveActivityFeed />
      </div>
    </div>
  );
}
