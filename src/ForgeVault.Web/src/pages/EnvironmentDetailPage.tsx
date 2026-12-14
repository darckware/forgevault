import { useState } from "react";
import { useNavigate, useParams } from "react-router-dom";
import { Plus, Trash2 } from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Table } from "@/components/ui/Table";
import { Modal } from "@/components/ui/Modal";
import { Badge } from "@/components/ui/Badge";
import { MonoId } from "@/components/ui/MonoId";
import { Spinner } from "@/components/ui/Spinner";
import { EmptyState } from "@/components/ui/EmptyState";
import { Breadcrumbs } from "@/components/layout/Breadcrumbs";
import { SecretStatusBadge } from "@/components/secrets/SecretStatusBadge";
import { SecretForm, type SecretFormValues } from "@/components/secrets/SecretForm";
import { environmentKindTone } from "@/lib/format";
import { SECRET_TYPE_LABELS } from "@/lib/secretValue";
import { useEnvironment } from "@/hooks/useEnvironments";
import { useCreateSecret, useDeleteSecret, useSecrets } from "@/hooks/useSecrets";
import { ApiError } from "@/lib/api";
import type { SecretResponse } from "@/types/api";

export function EnvironmentDetailPage() {
  const { envId } = useParams<{ envId: string }>();
  const { data: environment, isLoading: envLoading } = useEnvironment(envId);
  const { data: secrets, isLoading: secretsLoading } = useSecrets(envId);
  const createSecret = useCreateSecret(envId!);
  const deleteSecret = useDeleteSecret(envId);
  const [modalOpen, setModalOpen] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<SecretResponse | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const navigate = useNavigate();

  const onConfirmDelete = async () => {
    if (!deleteTarget) return;
    setDeleteError(null);
    try {
      await deleteSecret.mutateAsync(deleteTarget.id);
      setDeleteTarget(null);
    } catch (err) {
      setDeleteError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Erro ao excluir segredo.");
    }
  };

  const onCreate = async (values: SecretFormValues) => {
    setServerError(null);
    try {
      await createSecret.mutateAsync({
        ...values,
        expiresAt: values.expiresAt ? new Date(values.expiresAt).toISOString() : undefined,
      });
      setModalOpen(false);
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to create");
    }
  };

  if (envLoading || !environment) {
    return <Spinner />;
  }

  return (
    <div className="flex flex-col gap-6">
      <Breadcrumbs
        items={[
          { label: "Organizations", to: "/organizations" },
          { label: "Project", to: `/projects/${environment.projectId}` },
          { label: environment.name },
        ]}
      />

      <Card title="Environment">
        <div className="flex items-center gap-4">
          <Badge tone={environmentKindTone(environment.name)}>{environment.name}</Badge>
          <span className="text-sm text-slate-400">Slug: {environment.slug}</span>
        </div>
      </Card>

      <Card
        title="Secrets"
        actions={
          <Button size="sm" onClick={() => setModalOpen(true)}>
            <Plus className="h-4 w-4" />
            New Secret
          </Button>
        }
      >
        {secretsLoading ? (
          <Spinner />
        ) : !secrets || secrets.length === 0 ? (
          <EmptyState message="No secrets yet." />
        ) : (
          <Table<SecretResponse>
            keyField="id"
            rows={secrets}
            onRowClick={(s) => navigate(`/secrets/${s.id}`)}
            columns={[
              { key: "name", header: "Name", render: (s) => <MonoId value={s.name} truncate={false} copyable={false} /> },
              { key: "type", header: "Type", render: (s) => SECRET_TYPE_LABELS[s.type] },
              { key: "status", header: "Status", render: (s) => <SecretStatusBadge status={s.status} /> },
              { key: "currentVersion", header: "Version", render: (s) => `#${s.currentVersion}` },
              {
                key: "actions",
                header: "",
                className: "w-12 text-right",
                render: (s) => (
                  <button
                    type="button"
                    aria-label={`Excluir ${s.name}`}
                    title="Excluir segredo"
                    onClick={(e) => {
                      e.stopPropagation();
                      setDeleteError(null);
                      setDeleteTarget(s);
                    }}
                    className="inline-flex h-8 w-8 items-center justify-center rounded-lg text-slate-400 transition-colors hover:bg-rose-500/15 hover:text-rose-400"
                  >
                    <Trash2 className="h-4 w-4" />
                  </button>
                ),
              },
            ]}
          />
        )}

        <Modal open={modalOpen} onClose={() => setModalOpen(false)} title="New Secret">
          <SecretForm onSubmit={onCreate} isSubmitting={createSecret.isPending} serverError={serverError ?? undefined} />
        </Modal>

        <Modal
          open={deleteTarget !== null}
          onClose={() => !deleteSecret.isPending && setDeleteTarget(null)}
          title="Excluir segredo"
        >
          {deleteTarget && (
            <div className="space-y-4">
              <p className="text-sm text-slate-300">
                Tem certeza que deseja excluir permanentemente a chave{" "}
                <code className="rounded bg-slate-800 px-1.5 py-0.5 font-mono text-rose-300">
                  {deleteTarget.name}
                </code>
                ?
              </p>
              {deleteTarget.status === "Active" && (
                <p className="rounded-lg border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-xs text-amber-200">
                  Atenção: esta chave está <strong>Ativa</strong>. A exclusão é permanente e revogará automaticamente
                  qualquer MCP Assignment que a utilize.
                </p>
              )}
              {deleteError && (
                <p className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-3 py-2 text-xs text-rose-200">
                  {deleteError}
                </p>
              )}
              <div className="flex justify-end gap-2 pt-2">
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  disabled={deleteSecret.isPending}
                  onClick={() => setDeleteTarget(null)}
                >
                  Cancelar
                </Button>
                <Button
                  type="button"
                  variant="danger"
                  size="sm"
                  disabled={deleteSecret.isPending}
                  onClick={onConfirmDelete}
                >
                  {deleteSecret.isPending ? "Excluindo..." : "Excluir"}
                </Button>
              </div>
            </div>
          )}
        </Modal>
      </Card>
    </div>
  );
}
