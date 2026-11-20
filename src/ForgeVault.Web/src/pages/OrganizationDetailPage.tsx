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
import { statusTone, formatDateTime } from "@/lib/format";
import { useOrganization } from "@/hooks/useOrganizations";
import { useCreateProject, useDeleteProject, useProjects, useUpdateProject } from "@/hooks/useProjects";
import { ApiError } from "@/lib/api";
import type { ProjectResponse, ProjectStatus } from "@/types/api";

const schema = z.object({
  name: z.string().min(1, "Required"),
  slug: z.string().min(1, "Required"),
  description: z.string().optional(),
});
type FormValues = z.infer<typeof schema>;

const editSchema = z.object({
  name: z.string().min(1, "Required"),
  slug: z.string().min(1, "Required"),
  description: z.string().optional(),
  status: z.enum(["Active", "Suspended"]),
});
type EditFormValues = z.infer<typeof editSchema>;

const STATUS_OPTIONS: { value: ProjectStatus; label: string }[] = [
  { value: "Active", label: "Active" },
  { value: "Suspended", label: "Suspended" },
];

export function OrganizationDetailPage() {
  const { orgId } = useParams<{ orgId: string }>();
  const { data: organization, isLoading: orgLoading } = useOrganization(orgId);
  const { data: projects, isLoading: projectsLoading } = useProjects(orgId);
  const createProject = useCreateProject(orgId!);
  const updateProject = useUpdateProject(orgId!);
  const deleteProject = useDeleteProject(orgId!);
  const [modalOpen, setModalOpen] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);
  const [projectToEdit, setProjectToEdit] = useState<ProjectResponse | null>(null);
  const [editError, setEditError] = useState<string | null>(null);
  const [projectToDelete, setProjectToDelete] = useState<ProjectResponse | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const navigate = useNavigate();

  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<FormValues>({ resolver: zodResolver(schema) });

  const {
    register: registerEdit,
    handleSubmit: handleEditSubmit,
    reset: resetEdit,
    formState: { errors: editErrors },
  } = useForm<EditFormValues>({ resolver: zodResolver(editSchema) });

  const onCreate = async (values: FormValues) => {
    setServerError(null);
    try {
      await createProject.mutateAsync(values);
      setModalOpen(false);
      reset();
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to create");
    }
  };

  const openEditModal = (project: ProjectResponse) => {
    setEditError(null);
    setProjectToEdit(project);
    resetEdit({
      name: project.name,
      slug: project.slug,
      description: project.description ?? "",
      status: project.status,
    });
  };

  const closeEditModal = () => {
    if (updateProject.isPending) {
      return;
    }
    setProjectToEdit(null);
    setEditError(null);
  };

  const onEdit = async (values: EditFormValues) => {
    if (!projectToEdit) {
      return;
    }
    setEditError(null);
    try {
      await updateProject.mutateAsync({ id: projectToEdit.id, ...values });
      setProjectToEdit(null);
    } catch (err) {
      if (err instanceof ApiError) {
        if (err.status === 403) {
          setEditError("You do not have permission to edit this project.");
        } else {
          setEditError(err.body?.error ?? err.message);
        }
      } else {
        setEditError("Failed to update project.");
      }
    }
  };

  const openDeleteModal = (project: ProjectResponse) => {
    setDeleteError(null);
    setProjectToDelete(project);
  };

  const closeDeleteModal = () => {
    if (deleteProject.isPending) {
      return;
    }
    setProjectToDelete(null);
    setDeleteError(null);
  };

  const handleConfirmDelete = async () => {
    if (!projectToDelete) {
      return;
    }
    setDeleteError(null);
    try {
      await deleteProject.mutateAsync(projectToDelete.id);
      setProjectToDelete(null);
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.body?.error;
        if (err.status === 403) {
          setDeleteError("You do not have permission to delete this project.");
        } else if (code === "project_has_environments") {
          setDeleteError("Cannot delete a project that still has environments.");
        } else {
          setDeleteError(code ?? err.message);
        }
      } else {
        setDeleteError("Failed to delete project.");
      }
    }
  };

  if (orgLoading || !organization) {
    return <Spinner />;
  }

  return (
    <div className="flex flex-col gap-6">
      <Breadcrumbs items={[{ label: "Organizations", to: "/organizations" }, { label: organization.name }]} />

      <Card title="Organization">
        <div className="flex items-center gap-4">
          <span className="text-lg font-medium text-slate-100">{organization.name}</span>
          <Badge tone={statusTone(organization.status)}>{organization.status}</Badge>
        </div>
        <p className="mt-1 text-sm text-slate-500">Slug: {organization.slug}</p>
      </Card>

      <Card
        title="Projects"
        actions={
          <Button size="sm" onClick={() => setModalOpen(true)}>
            <Plus className="h-4 w-4" />
            New Project
          </Button>
        }
      >
        {projectsLoading ? (
          <Spinner />
        ) : !projects || projects.length === 0 ? (
          <EmptyState message="No projects yet." />
        ) : (
          <Table<ProjectResponse>
            keyField="id"
            rows={projects}
            onRowClick={(p) => navigate(`/projects/${p.id}`)}
            columns={[
              { key: "name", header: "Name" },
              { key: "slug", header: "Slug" },
              { key: "status", header: "Status", render: (p) => <Badge tone={statusTone(p.status)}>{p.status}</Badge> },
              { key: "createdAt", header: "Created", render: (p) => formatDateTime(p.createdAt) },
              {
                key: "actions",
                header: "",
                render: (p) => (
                  <div className="flex items-center justify-end gap-3">
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        openEditModal(p);
                      }}
                      className="text-slate-500 hover:text-vault-accent"
                      aria-label={`Edit ${p.name}`}
                    >
                      <Pencil className="h-4 w-4" />
                    </button>
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        openDeleteModal(p);
                      }}
                      className="text-slate-500 hover:text-vault-danger"
                      aria-label={`Delete ${p.name}`}
                    >
                      <Trash2 className="h-4 w-4" />
                    </button>
                  </div>
                ),
              },
            ]}
          />
        )}

        <Modal open={modalOpen} onClose={() => setModalOpen(false)} title="New Project">
          <form onSubmit={handleSubmit(onCreate)} className="flex flex-col gap-3">
            <Input label="Name" {...register("name")} error={errors.name?.message} />
            <Input label="Slug" {...register("slug")} error={errors.slug?.message} />
            <Input label="Description (optional)" {...register("description")} />
            {serverError && <p className="text-sm text-vault-danger">{serverError}</p>}
            <Button type="submit" isLoading={createProject.isPending}>
              Create
            </Button>
          </form>
        </Modal>

        <Modal open={projectToEdit !== null} onClose={closeEditModal} title="Edit Project">
          <form onSubmit={handleEditSubmit(onEdit)} className="flex flex-col gap-3">
            <Input id="edit-project-name" label="Name" {...registerEdit("name")} error={editErrors.name?.message} />
            <Input id="edit-project-slug" label="Slug" {...registerEdit("slug")} error={editErrors.slug?.message} />
            <Input id="edit-project-description" label="Description (optional)" {...registerEdit("description")} />
            <Select id="edit-project-status" label="Status" options={STATUS_OPTIONS} {...registerEdit("status")} error={editErrors.status?.message} />
            {editError && (
              <p role="alert" className="text-sm text-vault-danger">
                {editError}
              </p>
            )}
            <div className="mt-1 flex justify-end gap-2">
              <Button type="button" variant="secondary" onClick={closeEditModal} disabled={updateProject.isPending}>
                Cancel
              </Button>
              <Button type="submit" isLoading={updateProject.isPending}>
                Save
              </Button>
            </div>
          </form>
        </Modal>

        <Modal
          open={projectToDelete !== null}
          onClose={closeDeleteModal}
          title="Delete Project"
          footer={
            <>
              <Button type="button" variant="secondary" onClick={closeDeleteModal} disabled={deleteProject.isPending}>
                Cancel
              </Button>
              <Button type="button" variant="danger" onClick={handleConfirmDelete} isLoading={deleteProject.isPending}>
                Delete
              </Button>
            </>
          }
        >
          {projectToDelete && (
            <div className="flex flex-col gap-3">
              <p className="text-sm text-slate-300">
                Are you sure you want to delete project{" "}
                <span className="font-semibold text-slate-100">{projectToDelete.name}</span>{" "}
                (<span className="font-mono text-xs text-slate-400">{projectToDelete.slug}</span>)?
              </p>
              <p className="text-xs text-slate-400">
                This action cannot be undone. Projects with existing environments cannot be deleted.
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
