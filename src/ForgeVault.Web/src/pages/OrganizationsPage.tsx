import { useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useNavigate } from "react-router-dom";
import { Pencil, Plus, Trash2 } from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Table } from "@/components/ui/Table";
import { Modal } from "@/components/ui/Modal";
import { Input } from "@/components/ui/Input";
import { Select } from "@/components/ui/Select";
import { Badge } from "@/components/ui/Badge";
import { MonoId } from "@/components/ui/MonoId";
import { Spinner } from "@/components/ui/Spinner";
import { EmptyState } from "@/components/ui/EmptyState";
import { statusTone, formatDateTime } from "@/lib/format";
import { useCreateOrganization, useDeleteOrganization, useOrganizations, useUpdateOrganization } from "@/hooks/useOrganizations";
import { ApiError } from "@/lib/api";
import type { OrganizationResponse, OrganizationStatus } from "@/types/api";

const schema = z.object({ name: z.string().min(1, "Required"), slug: z.string().min(1, "Required") });
type FormValues = z.infer<typeof schema>;

const editSchema = z.object({
  name: z.string().min(1, "Required"),
  slug: z.string().min(1, "Required"),
  status: z.enum(["Active", "Suspended"]),
});
type EditFormValues = z.infer<typeof editSchema>;

const STATUS_OPTIONS: { value: OrganizationStatus; label: string }[] = [
  { value: "Active", label: "Active" },
  { value: "Suspended", label: "Suspended" },
];

export function OrganizationsPage() {
  const { data: organizations, isLoading } = useOrganizations();
  const createOrg = useCreateOrganization();
  const updateOrg = useUpdateOrganization();
  const deleteOrg = useDeleteOrganization();
  const [modalOpen, setModalOpen] = useState(false);
  const [serverError, setServerError] = useState<string | null>(null);
  const [orgToEdit, setOrgToEdit] = useState<OrganizationResponse | null>(null);
  const [editError, setEditError] = useState<string | null>(null);
  const [orgToDelete, setOrgToDelete] = useState<OrganizationResponse | null>(null);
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
      await createOrg.mutateAsync(values);
      setModalOpen(false);
      reset();
    } catch (err) {
      setServerError(err instanceof ApiError ? err.body?.error ?? err.message : "Failed to create");
    }
  };

  const openEditModal = (org: OrganizationResponse) => {
    setEditError(null);
    setOrgToEdit(org);
    resetEdit({ name: org.name, slug: org.slug, status: org.status });
  };

  const closeEditModal = () => {
    if (updateOrg.isPending) {
      return;
    }
    setOrgToEdit(null);
    setEditError(null);
  };

  const onEdit = async (values: EditFormValues) => {
    if (!orgToEdit) {
      return;
    }
    setEditError(null);
    try {
      await updateOrg.mutateAsync({ id: orgToEdit.id, ...values });
      setOrgToEdit(null);
    } catch (err) {
      if (err instanceof ApiError) {
        if (err.status === 403) {
          setEditError("You do not have permission to edit this organization.");
        } else {
          setEditError(err.body?.error ?? err.message);
        }
      } else {
        setEditError("Failed to update organization.");
      }
    }
  };

  const openDeleteModal = (org: OrganizationResponse) => {
    setDeleteError(null);
    setOrgToDelete(org);
  };

  const closeDeleteModal = () => {
    if (deleteOrg.isPending) {
      return;
    }
    setOrgToDelete(null);
    setDeleteError(null);
  };

  const handleConfirmDelete = async () => {
    if (!orgToDelete) {
      return;
    }
    setDeleteError(null);
    try {
      await deleteOrg.mutateAsync(orgToDelete.id);
      setOrgToDelete(null);
    } catch (err) {
      if (err instanceof ApiError) {
        const code = err.body?.error;
        if (err.status === 403) {
          setDeleteError("You do not have permission to delete this organization.");
        } else if (code === "organization_has_projects") {
          setDeleteError("Cannot delete an organization that still has projects.");
        } else {
          setDeleteError(code ?? err.message);
        }
      } else {
        setDeleteError("Failed to delete organization.");
      }
    }
  };

  return (
    <Card
      title="Organizations"
      actions={
        <Button size="sm" onClick={() => setModalOpen(true)}>
          <Plus className="h-4 w-4" />
          New Organization
        </Button>
      }
    >
      {isLoading ? (
        <Spinner />
      ) : !organizations || organizations.length === 0 ? (
        <EmptyState message="No organizations yet." />
      ) : (
        <Table<OrganizationResponse>
          keyField="id"
          rows={organizations}
          onRowClick={(org) => navigate(`/organizations/${org.id}`)}
          columns={[
            { key: "name", header: "Name" },
            { key: "slug", header: "Slug", render: (o) => <MonoId value={o.slug} copyable={false} truncate={false} /> },
            { key: "status", header: "Status", render: (o) => <Badge tone={statusTone(o.status)}>{o.status}</Badge> },
            { key: "createdAt", header: "Created", render: (o) => formatDateTime(o.createdAt) },
            {
              key: "actions",
              header: "",
              render: (o) => (
                <div className="flex items-center justify-end gap-3">
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation();
                      openEditModal(o);
                    }}
                    className="text-slate-500 hover:text-vault-accent"
                    aria-label={`Edit ${o.name}`}
                  >
                    <Pencil className="h-4 w-4" />
                  </button>
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation();
                      openDeleteModal(o);
                    }}
                    className="text-slate-500 hover:text-vault-danger"
                    aria-label={`Delete ${o.name}`}
                  >
                    <Trash2 className="h-4 w-4" />
                  </button>
                </div>
              ),
            },
          ]}
        />
      )}

      <Modal open={modalOpen} onClose={() => setModalOpen(false)} title="New Organization">
        <form onSubmit={handleSubmit(onCreate)} className="flex flex-col gap-3">
          <Input label="Name" {...register("name")} error={errors.name?.message} />
          <Input label="Slug" {...register("slug")} error={errors.slug?.message} />
          {serverError && <p className="text-sm text-vault-danger">{serverError}</p>}
          <Button type="submit" isLoading={createOrg.isPending}>
            Create
          </Button>
        </form>
      </Modal>

      <Modal open={orgToEdit !== null} onClose={closeEditModal} title="Edit Organization">
        <form onSubmit={handleEditSubmit(onEdit)} className="flex flex-col gap-3">
          <Input id="edit-org-name" label="Name" {...registerEdit("name")} error={editErrors.name?.message} />
          <Input id="edit-org-slug" label="Slug" {...registerEdit("slug")} error={editErrors.slug?.message} />
          <Select id="edit-org-status" label="Status" options={STATUS_OPTIONS} {...registerEdit("status")} error={editErrors.status?.message} />
          {editError && (
            <p role="alert" className="text-sm text-vault-danger">
              {editError}
            </p>
          )}
          <div className="mt-1 flex justify-end gap-2">
            <Button type="button" variant="secondary" onClick={closeEditModal} disabled={updateOrg.isPending}>
              Cancel
            </Button>
            <Button type="submit" isLoading={updateOrg.isPending}>
              Save
            </Button>
          </div>
        </form>
      </Modal>

      <Modal
        open={orgToDelete !== null}
        onClose={closeDeleteModal}
        title="Delete Organization"
        footer={
          <>
            <Button type="button" variant="secondary" onClick={closeDeleteModal} disabled={deleteOrg.isPending}>
              Cancel
            </Button>
            <Button type="button" variant="danger" onClick={handleConfirmDelete} isLoading={deleteOrg.isPending}>
              Delete
            </Button>
          </>
        }
      >
        {orgToDelete && (
          <div className="flex flex-col gap-3">
            <p className="text-sm text-slate-300">
              Are you sure you want to delete organization{" "}
              <span className="font-semibold text-slate-100">{orgToDelete.name}</span>{" "}
              (<span className="font-mono text-xs text-slate-400">{orgToDelete.slug}</span>)?
            </p>
            <p className="text-xs text-slate-400">
              This action cannot be undone. Organizations with existing projects cannot be deleted.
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
  );
}
