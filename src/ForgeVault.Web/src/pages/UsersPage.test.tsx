import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { UsersPage } from "./UsersPage";

const mockCreateMutateAsync = vi.fn();

vi.mock("@/hooks/useUsers", () => ({
  useUsers: () => ({
    data: [
      {
        id: "u-1",
        email: "admin@example.com",
        mfaEnabled: true,
        isActive: true,
        username: "admin",
        firstName: "Marcelo",
        lastName: "Admin",
        avatarDataUrl: null,
        isAdmin: true,
        accessProfile: "Admin" as const,
        createdAt: "2026-12-01T10:00:00Z",
      },
    ],
    isLoading: false,
  }),
  useCreateUser: () => ({ mutateAsync: mockCreateMutateAsync, isPending: false }),
  useSetUserActive: () => ({ mutate: vi.fn(), isPending: false }),
  useUpdateUser: () => ({ mutate: vi.fn(), isPending: false }),
  useDeleteUser: () => ({ mutate: vi.fn(), isPending: false }),
}));

vi.mock("@/hooks/useOrganizations", () => ({
  useOrganizations: () => ({
    data: [{ id: "org-1", name: "Darckware", slug: "darckware", status: "Active" }],
    isLoading: false,
  }),
}));

vi.mock("@/hooks/useAuth", () => ({
  useMe: () => ({ data: { id: "u-1" } }),
}));

function renderPage() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter>
        <UsersPage />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

describe("UsersPage inline form and access profiles", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("renders the New User form inline with a 32-character password generator", () => {
    renderPage();

    expect(screen.getByText("New User")).toBeInTheDocument();
    const passwordInput = screen.getByLabelText("Initial password (32 chars)") as HTMLInputElement;
    expect(passwordInput.value).toHaveLength(32);

    const first = passwordInput.value;
    fireEvent.click(screen.getByRole("button", { name: /Gerar senha \(32 caracteres\)/i }));
    expect(passwordInput.value).toHaveLength(32);
    expect(passwordInput.value).not.toBe(first);
  });

  it("allows creating an Agent user with username only (email optional) and initial organization role", async () => {
    mockCreateMutateAsync.mockResolvedValueOnce({
      id: "u-2",
      email: null,
      username: "lia-agente",
      firstName: "Lia",
      lastName: "Agente",
      accessProfile: "Agent",
    });

    renderPage();

    fireEvent.change(screen.getByLabelText("First name (optional)"), { target: { value: "Lia" } });
    fireEvent.change(screen.getByLabelText("Last name (optional)"), { target: { value: "Agente" } });
    fireEvent.change(screen.getByLabelText("Username"), { target: { value: "lia-agente" } });
    fireEvent.change(screen.getByLabelText("Perfil de acesso"), { target: { value: "Agent" } });
    fireEvent.change(screen.getByLabelText("Organization (atribuir role inicial)"), { target: { value: "org-1" } });
    const passwordValue = (screen.getByLabelText("Initial password (32 chars)") as HTMLInputElement).value;

    fireEvent.click(screen.getByRole("button", { name: /Create User/i }));

    await waitFor(() => {
      expect(mockCreateMutateAsync).toHaveBeenCalledWith({
        email: undefined,
        password: passwordValue,
        username: "lia-agente",
        firstName: "Lia",
        lastName: "Agente",
        accessProfile: "Agent",
        organizationId: "org-1",
      });
    });
  });

  it("requires at least email or username", async () => {
    renderPage();

    fireEvent.click(screen.getByRole("button", { name: /Create User/i }));

    await waitFor(() => {
      expect(screen.getByText("Informe pelo menos Email ou Username")).toBeInTheDocument();
    });
    expect(mockCreateMutateAsync).not.toHaveBeenCalled();
  });
});
