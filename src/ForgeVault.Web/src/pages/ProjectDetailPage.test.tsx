import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ProjectDetailPage } from "./ProjectDetailPage";
import { ApiError } from "@/lib/api";

const mockNavigate = vi.fn();
vi.mock("react-router-dom", async () => {
  const actual = await vi.importActual<typeof import("react-router-dom")>("react-router-dom");
  return { ...actual, useNavigate: () => mockNavigate };
});

const mockUpdateMutateAsync = vi.fn();
const mockDeleteMutateAsync = vi.fn();

const mockProject = {
  id: "proj-1",
  organizationId: "org-1",
  name: "rede",
  slug: "rede",
  description: "Gestão",
  status: "Active" as const,
  createdAt: "2026-11-20T00:37:53Z",
  updatedAt: "2026-11-20T00:37:53Z",
};

const mockEnvironments = [
  {
    id: "env-1",
    projectId: "proj-1",
    name: "Production" as const,
    slug: "administrator",
    createdAt: "2026-11-20T00:40:01Z",
  },
];

vi.mock("@/hooks/useProjects", () => ({
  useProject: () => ({ data: mockProject, isLoading: false }),
}));

vi.mock("@/hooks/useEnvironments", () => ({
  useEnvironments: () => ({ data: mockEnvironments, isLoading: false }),
  useCreateEnvironment: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useUpdateEnvironment: () => ({ mutateAsync: mockUpdateMutateAsync, isPending: false }),
  useDeleteEnvironment: () => ({ mutateAsync: mockDeleteMutateAsync, isPending: false }),
}));

function renderPage() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={["/projects/proj-1"]}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectDetailPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe("ProjectDetailPage environment edit and delete modals", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("opens edit modal pre-filled with environment values without navigating and saves changes", async () => {
    mockUpdateMutateAsync.mockResolvedValueOnce(undefined);
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Edit administrator" }));

    expect(mockNavigate).not.toHaveBeenCalled();
    expect(screen.getByText("Edit Environment")).toBeInTheDocument();
    expect(screen.getByLabelText("Kind")).toHaveValue("Production");
    expect(screen.getByLabelText("Slug")).toHaveValue("administrator");

    fireEvent.change(screen.getByLabelText("Kind"), { target: { value: "Staging" } });
    fireEvent.change(screen.getByLabelText("Slug"), { target: { value: "staging" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => {
      expect(mockUpdateMutateAsync).toHaveBeenCalledWith({
        id: "env-1",
        name: "Staging",
        slug: "staging",
      });
    });
    await waitFor(() => {
      expect(screen.queryByText("Edit Environment")).not.toBeInTheDocument();
    });
  });

  it("opens delete confirmation modal and deletes environment on confirm", async () => {
    mockDeleteMutateAsync.mockResolvedValueOnce(undefined);
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete administrator" }));

    expect(mockNavigate).not.toHaveBeenCalled();
    expect(screen.getByText("Delete Environment")).toBeInTheDocument();
    expect(mockDeleteMutateAsync).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(mockDeleteMutateAsync).toHaveBeenCalledWith("env-1");
    });
    await waitFor(() => {
      expect(screen.queryByText("Delete Environment")).not.toBeInTheDocument();
    });
  });

  it("displays friendly error inside delete modal when environment has secrets", async () => {
    mockDeleteMutateAsync.mockRejectedValueOnce(new ApiError("HTTP 409", 409, { error: "environment_has_secrets" }));
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete administrator" }));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(screen.getByText("Cannot delete an environment that still has secrets.")).toBeInTheDocument();
    });
    expect(screen.getByText("Delete Environment")).toBeInTheDocument();
  });
});
