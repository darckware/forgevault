import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { OrganizationDetailPage } from "./OrganizationDetailPage";
import { ApiError } from "@/lib/api";

const mockNavigate = vi.fn();
vi.mock("react-router-dom", async () => {
  const actual = await vi.importActual<typeof import("react-router-dom")>("react-router-dom");
  return { ...actual, useNavigate: () => mockNavigate };
});

const mockUpdateMutateAsync = vi.fn();
const mockDeleteMutateAsync = vi.fn();

const mockOrganization = {
  id: "org-1",
  name: "semed",
  slug: "semed",
  status: "Active" as const,
  createdAt: "2026-11-20T00:37:25Z",
  updatedAt: "2026-11-20T00:37:25Z",
};

const mockProjects = [
  {
    id: "proj-1",
    organizationId: "org-1",
    name: "Rede",
    slug: "rede",
    description: "Infra de rede",
    status: "Active" as const,
    createdAt: "2026-11-20T00:37:53Z",
    updatedAt: "2026-11-20T00:37:53Z",
  },
];

vi.mock("@/hooks/useOrganizations", () => ({
  useOrganization: () => ({ data: mockOrganization, isLoading: false }),
}));

vi.mock("@/hooks/useProjects", () => ({
  useProjects: () => ({ data: mockProjects, isLoading: false }),
  useCreateProject: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useUpdateProject: () => ({ mutateAsync: mockUpdateMutateAsync, isPending: false }),
  useDeleteProject: () => ({ mutateAsync: mockDeleteMutateAsync, isPending: false }),
}));

function renderPage() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={["/organizations/org-1"]}>
        <Routes>
          <Route path="/organizations/:orgId" element={<OrganizationDetailPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe("OrganizationDetailPage project edit and delete modals", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("opens edit modal pre-filled with project values without navigating and saves changes", async () => {
    mockUpdateMutateAsync.mockResolvedValueOnce(undefined);
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Edit Rede" }));

    expect(mockNavigate).not.toHaveBeenCalled();
    expect(screen.getByText("Edit Project")).toBeInTheDocument();
    expect(screen.getByLabelText("Name")).toHaveValue("Rede");
    expect(screen.getByLabelText("Slug")).toHaveValue("rede");
    expect(screen.getByLabelText("Description (optional)")).toHaveValue("Infra de rede");
    expect(screen.getByLabelText("Status")).toHaveValue("Active");

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Rede Principal" } });
    fireEvent.change(screen.getByLabelText("Slug"), { target: { value: "rede-principal" } });
    fireEvent.change(screen.getByLabelText("Status"), { target: { value: "Suspended" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => {
      expect(mockUpdateMutateAsync).toHaveBeenCalledWith({
        id: "proj-1",
        name: "Rede Principal",
        slug: "rede-principal",
        description: "Infra de rede",
        status: "Suspended",
      });
    });
    await waitFor(() => {
      expect(screen.queryByText("Edit Project")).not.toBeInTheDocument();
    });
  });

  it("opens delete confirmation modal and deletes project on confirm", async () => {
    mockDeleteMutateAsync.mockResolvedValueOnce(undefined);
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete Rede" }));

    expect(mockNavigate).not.toHaveBeenCalled();
    expect(screen.getByText("Delete Project")).toBeInTheDocument();
    expect(mockDeleteMutateAsync).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(mockDeleteMutateAsync).toHaveBeenCalledWith("proj-1");
    });
    await waitFor(() => {
      expect(screen.queryByText("Delete Project")).not.toBeInTheDocument();
    });
  });

  it("displays friendly error inside delete modal when project has environments", async () => {
    mockDeleteMutateAsync.mockRejectedValueOnce(new ApiError("HTTP 409", 409, { error: "project_has_environments" }));
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete Rede" }));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(screen.getByText("Cannot delete a project that still has environments.")).toBeInTheDocument();
    });
    expect(screen.getByText("Delete Project")).toBeInTheDocument();
  });
});
