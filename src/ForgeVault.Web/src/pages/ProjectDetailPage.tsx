import { useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useNavigate, useParams } from "react-router-dom";
import { Pencil, Plus, Trash2 } from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Table } from "@/components/ui/Table";
import { Modal } from "@/components/ui/Modal";
import { Input } from "@/components/ui/Input";
import { Select } from "@/components/ui/Select";
import { Badge } from "@/components/ui/Badge";
import { Spinner } from "@/components/ui/Spinner";
import { EmptyState } from "@/components/ui/EmptyState";
import { Breadcrumbs } from "@/components/layout/Breadcrumbs";
import { statusTone, environmentKindTone, formatDateTime } from "@/lib/format";
import { useProject } from "@/hooks/useProjects";
import { useCreateEnvironment, useDeleteEnvironment, useEnvironments, useUpdateEnvironment } from "@/hooks/useEnvironments";
import { ApiError } from "@/lib/api";
import type { EnvironmentResponse } from "@/types/api";

const ENVIRONMENT_KINDS = ["Development", "Staging", "Production", "Shared"] as const;
const schema = z.object({ name: z.enum(ENVIRONMENT_KINDS), slug: z.string().min(1, "Required") });
type FormValues = z.infer<typeof schema>;

export function ProjectDetailPage() {
  const { projectId } = useParams<{ projectId: string }>();
  const { data: project, isLoading: projectLoading } = useProject(projectId);
  const { data: environments, isLoading: envsLoading } = useEnvironments(projectId);
  const createEnvironment = useCreateEnvironment(projectId!);
  const updateEnvironment = useUpdateEnvironment(projectId!);
  const deleteEnvironment = useDeleteEnvironment(projectId!);
  const [modalOpen, setModalOpen] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);
  const [envToEdit, setEnvToEdit] = useState<EnvironmentResponse | null>(null);
  const [editError, setEditError] = useState<string | null>(null);
  const [envToDelete, setEnvToDelete] = useState<EnvironmentResponse | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const navigate = useNavigate();

  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { name: "Development" } });

  const {
    register: registerEdit,
    handleSubmit: handleEditSubmit,
    reset: resetEdit,
    formState: { errors: editErrors },
  } = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { name: "Development", slug: "" } });

  const onCreate = async (values: FormValues) => {
    setServerError(null);
    try {
      await createEnvironment.mutateAsync(values);
      setModalOpen(false);
      reset();
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to create");
    }
  };

  const openEditModal = (env: EnvironmentResponse) => {
    setEditError(null);
    setEnvToEdit(env);
    resetEdit({ name: env.name, slug: env.slug });
  };

  const closeEditModal = () => {
    if (updateEnvironment.isPending) {
      return;
    }
    setEnvToEdit(null);
    setEditError(null);
  };

  const onEdit = async (values: FormValues) => {
    if (!envToEdit) {
      return;
    }
    setEditError(null);
    try {
      await updateEnvironment.mutateAsync({ id: envToEdit.id, ...values });
      setEnvToEdit(null);
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.body?.error;
        if (err.status === 403) {
          setEditError("You do not have permission to edit this environment.");
        } else if (code === "environment_name_taken") {
          setEditError("An environment with this kind already exists in this project.");
        } else if (code === "environment_slug_taken") {
          setEditError("An environment with this slug already exists in this project.");
        } else {
          setEditError(code ?? err.message);
        }
      } else {
        setEditError("Failed to update environment.");
      }
    }
  };

  const openDeleteModal = (env: EnvironmentResponse) => {
    setDeleteError(null);
    setEnvToDelete(env);
  };

  const closeDeleteModal = () => {
    if (deleteEnvironment.isPending) {
      return;
    }
    setEnvToDelete(null);
    setDeleteError(null);
  };

  const handleConfirmDelete = async () => {
    if (!envToDelete) {
      return;
    }
    setDeleteError(null);
    try {
      await deleteEnvironment.mutateAsync(envToDelete.id);
      setEnvToDelete(null);
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.body?.error;
        if (err.status === 403) {
          setDeleteError("You do not have permission to delete this environment.");
        } else if (code === "environment_has_secrets") {
          setDeleteError("Cannot delete an environment that still has secrets.");
        } else {
          setDeleteError(code ?? err.message);
        }
      } else {
        setDeleteError("Failed to delete environment.");
      }
    }
  };

  if (projectLoading || !project) {
    return <Spinner />;
  }

  return (
    <div className="flex flex-col gap-6">
      <Breadcrumbs
        items={[
          { label: "Organizations", to: "/organizations" },
          { label: "Organization", to: `/organizations/${project.organizationId}` },
          { label: project.name },
        ]}
      />

      <Card title="Project">
        <div className="flex items-center gap-4">
          <span className="text-lg font-medium text-slate-100">{project.name}</span>
          <Badge tone={statusTone(project.status)}>{project.status}</Badge>
        </div>
        <p className="mt-1 text-sm text-slate-500">Slug: {project.slug}</p>
        {project.description && <p className="mt-1 text-sm text-slate-400">{project.description}</p>}
      </Card>

      <Card
        title="Environments"
        actions={
          <Button size="sm" onClick={() => setModalOpen(true)}>
            <Plus className="h-4 w-4" />
            New Environment
          </Button>
        }
      >
        {envsLoading ? (
          <Spinner />
        ) : !environments || environments.length === 0 ? (
          <EmptyState message="No environments yet." />
        ) : (
          <Table<EnvironmentResponse>
            keyField="id"
            rows={environments}
            onRowClick={(e) => navigate(`/environments/${e.id}`)}
            columns={[
              { key: "name", header: "Kind", render: (e) => <Badge tone={environmentKindTone(e.name)}>{e.name}</Badge> },
              { key: "slug", header: "Slug" },
              { key: "createdAt", header: "Created", render: (e) => formatDateTime(e.createdAt) },
              {
                key: "actions",
                header: "",
                render: (e) => (
                  <div className="flex items-center justify-end gap-3">
                    <button
                      type="button"
                      onClick={(ev) => {
                        ev.stopPropagation();
                        openEditModal(e);
                      }}
                      className="text-slate-500 hover:text-vault-accent"
                      aria-label={`Edit ${e.slug}`}
                    >
                      <Pencil className="h-4 w-4" />
                    </button>
                    <button
                      type="button"
                      onClick={(ev) => {
                        ev.stopPropagation();
                        openDeleteModal(e);
                      }}
                      className="text-slate-500 hover:text-vault-danger"
                      aria-label={`Delete ${e.slug}`}
                    >
                      <Trash2 className="h-4 w-4" />
                    </button>
                  </div>
                ),
              },
            ]}
          />
        )}

        <Modal open={modalOpen} onClose={() => setModalOpen(false)} title="New Environment">
          <form onSubmit={handleSubmit(onCreate)} className="flex flex-col gap-3">
            <Select
              label="Kind"
              options={ENVIRONMENT_KINDS.map((k) => ({ value: k, label: k }))}
              {...register("name")}
              error={errors.name?.message}
            />
            <Input label="Slug" {...register("slug")} error={errors.slug?.message} />
            {serverError && <p className="text-sm text-vault-danger">{serverError}</p>}
            <Button type="submit" isLoading={createEnvironment.isPending}>
              Create
            </Button>
          </form>
        </Modal>

        <Modal open={envToEdit !== null} onClose={closeEditModal} title="Edit Environment">
          <form onSubmit={handleEditSubmit(onEdit)} className="flex flex-col gap-3">
            <Select
              id="edit-env-kind"
              label="Kind"
              options={ENVIRONMENT_KINDS.map((k) => ({ value: k, label: k }))}
              {...registerEdit("name")}
              error={editErrors.name?.message}
            />
            <Input id="edit-env-slug" label="Slug" {...registerEdit("slug")} error={editErrors.slug?.message} />
            {editError && (
              <p role="alert" className="text-sm text-vault-danger">
                {editError}
              </p>
            )}
            <div className="mt-1 flex justify-end gap-2">
              <Button type="button" variant="secondary" onClick={closeEditModal} disabled={updateEnvironment.isPending}>
                Cancel
              </Button>
              <Button type="submit" isLoading={updateEnvironment.isPending}>
                Save
              </Button>
            </div>
          </form>
        </Modal>

        <Modal
          open={envToDelete !== null}
          onClose={closeDeleteModal}
          title="Delete Environment"
          footer={
            <>
              <Button type="button" variant="secondary" onClick={closeDeleteModal} disabled={deleteEnvironment.isPending}>
                Cancel
              </Button>
              <Button type="button" variant="danger" onClick={handleConfirmDelete} isLoading={deleteEnvironment.isPending}>
                Delete
              </Button>
            </>
          }
        >
          {envToDelete && (
            <div className="flex flex-col gap-3">
              <p className="text-sm text-slate-300">
                Are you sure you want to delete environment{" "}
                <span className="font-semibold text-slate-100">{envToDelete.name}</span>{" "}
                (<span className="font-mono text-xs text-slate-400">{envToDelete.slug}</span>)?
              </p>
              <p className="text-xs text-slate-400">
                This action cannot be undone. Environments with existing secrets cannot be deleted.
              </p>
              {deleteError && (
                <p role="alert" className="text-sm text-vault-danger">
                  {deleteError}
                </p>
              )}
            </div>
          )}
        </Modal>
      </Card>
    </div>
  );
}
