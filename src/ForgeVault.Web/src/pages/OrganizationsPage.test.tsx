import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { OrganizationsPage } from "./OrganizationsPage";
import { ApiError } from "@/lib/api";

const mockNavigate = vi.fn();
vi.mock("react-router-dom", async () => {
  const actual = await vi.importActual<typeof import("react-router-dom")>("react-router-dom");
  return { ...actual, useNavigate: () => mockNavigate };
});

const mockDeleteMutateAsync = vi.fn();
const mockOrganizations = [
  {
    id: "org-1",
    name: "SEMED",
    slug: "SEMED",
    status: "Active",
    createdAt: "2026-11-19T23:42:40Z",
    updatedAt: "2026-11-19T23:42:40Z",
  },
];

vi.mock("@/hooks/useOrganizations", () => ({
  useOrganizations: () => ({ data: mockOrganizations, isLoading: false }),
  useCreateOrganization: () => ({ mutateAsync: vi.fn(), isPending: false }),
  useDeleteOrganization: () => ({ mutateAsync: mockDeleteMutateAsync, isPending: false }),
}));

function renderPage() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter>
        <OrganizationsPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe("OrganizationsPage delete confirmation modal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("opens confirmation modal when clicking delete icon and cancels without deleting", () => {
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete SEMED" }));

    expect(mockNavigate).not.toHaveBeenCalled();
    expect(screen.getByText("Delete Organization")).toBeInTheDocument();
    expect(screen.getByText(/Are you sure you want to delete organization/i)).toBeInTheDocument();
    expect(mockDeleteMutateAsync).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByText("Delete Organization")).not.toBeInTheDocument();
    expect(mockDeleteMutateAsync).not.toHaveBeenCalled();
  });

  it("calls delete mutation and closes modal on confirm", async () => {
    mockDeleteMutateAsync.mockResolvedValueOnce(undefined);
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete SEMED" }));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(mockDeleteMutateAsync).toHaveBeenCalledWith("org-1");
    });
    await waitFor(() => {
      expect(screen.queryByText("Delete Organization")).not.toBeInTheDocument();
    });
  });

  it("displays permission error inside the modal when delete returns 403", async () => {
    mockDeleteMutateAsync.mockRejectedValueOnce(new ApiError("HTTP 403", 403));
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: "Delete SEMED" }));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));

    await waitFor(() => {
      expect(screen.getByText("You do not have permission to delete this organization.")).toBeInTheDocument();
    });
    expect(screen.getByText("Delete Organization")).toBeInTheDocument();
  });
});
