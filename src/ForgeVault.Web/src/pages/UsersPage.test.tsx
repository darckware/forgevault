import { describe, it, expect, vi, beforeEach } from "vitest";
import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { UsersPage } from "./UsersPage";

const mockCreateMutateAsync = vi.fn();
const mockUpdateMutateAsync = vi.fn();
const mockResetPasswordMutateAsync = vi.fn();
const mockChangeMyPasswordMutateAsync = vi.fn();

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
      {
        id: "u-2",
        email: null,
        mfaEnabled: false,
        isActive: true,
        username: "agente-ops",
        firstName: "Agente",
        lastName: "Ops",
        avatarDataUrl: null,
        isAdmin: false,
        accessProfile: "Agent" as const,
        createdAt: "2026-12-02T10:00:00Z",
      },
    ],
    isLoading: false,
  }),
  useCreateUser: () => ({ mutateAsync: mockCreateMutateAsync, isPending: false }),
  useSetUserActive: () => ({ mutate: vi.fn(), isPending: false }),
  useUpdateUser: () => ({ mutate: vi.fn(), mutateAsync: mockUpdateMutateAsync, isPending: false }),
  useResetUserPassword: () => ({ mutateAsync: mockResetPasswordMutateAsync, isPending: false }),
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
  useChangeMyPassword: () => ({ mutateAsync: mockChangeMyPasswordMutateAsync, isPending: false }),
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

describe("UsersPage main-area create, edit, and password reset", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("opens the New User form in the main area when clicking Adicionar and generates a 32-char password", () => {
    renderPage();

    expect(screen.queryByText("Novo usuário")).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Adicionar/i }));

    expect(screen.getByText("Novo usuário")).toBeInTheDocument();
    const passwordInput = screen.getByLabelText("Initial password (32 chars)") as HTMLInputElement;
    expect(passwordInput.value).toHaveLength(32);

    const first = passwordInput.value;
    fireEvent.click(screen.getByRole("button", { name: /Gerar senha \(32 caracteres\)/i }));
    expect(passwordInput.value).toHaveLength(32);
    expect(passwordInput.value).not.toBe(first);

    fireEvent.click(screen.getByRole("button", { name: /Voltar/i }));
    expect(screen.queryByText("Novo usuário")).not.toBeInTheDocument();
    expect(screen.getByText("Users")).toBeInTheDocument();
  });

  it("allows creating an Agent user with username only and shows one-time copyable password banner", async () => {
    mockCreateMutateAsync.mockResolvedValueOnce({
      id: "u-3",
      email: null,
      username: "ops-bot",
      firstName: "Ops",
      lastName: "Bot",
      accessProfile: "Agent",
    });

    renderPage();
    fireEvent.click(screen.getByRole("button", { name: /Adicionar/i }));

    fireEvent.change(screen.getByLabelText("First name (optional)"), { target: { value: "Ops" } });
    fireEvent.change(screen.getByLabelText("Last name (optional)"), { target: { value: "Bot" } });
    fireEvent.change(screen.getByLabelText("Username"), { target: { value: "ops-bot" } });
    fireEvent.change(screen.getByLabelText("Perfil de acesso"), { target: { value: "Agent" } });
    fireEvent.change(screen.getByLabelText("Organization (atribuir role inicial)"), { target: { value: "org-1" } });
    const passwordValue = (screen.getByLabelText("Initial password (32 chars)") as HTMLInputElement).value;

    fireEvent.click(screen.getByRole("button", { name: /Create User/i }));

    await waitFor(() => {
      expect(mockCreateMutateAsync).toHaveBeenCalledWith({
        email: undefined,
        password: passwordValue,
        username: "ops-bot",
        firstName: "Ops",
        lastName: "Bot",
        accessProfile: "Agent",
        organizationId: "org-1",
      });
    });

    await waitFor(() => {
      expect(screen.getByText('Usuário "Ops Bot" criado (Agente).')).toBeInTheDocument();
      expect(screen.getByText(passwordValue)).toBeInTheDocument();
    });
  });

  it("opens Edit User form from the edit icon and submits changes", async () => {
    mockUpdateMutateAsync.mockResolvedValueOnce({
      id: "u-2",
      email: "ops@example.com",
      username: "agente-ops",
      firstName: "Agente",
      lastName: "Atualizado",
      accessProfile: "Agent",
    });

    renderPage();
    fireEvent.click(screen.getByRole("button", { name: "Editar Agente Ops" }));

    expect(screen.getByText("Editar usuário — Agente Ops")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Last name (optional)"), { target: { value: "Atualizado" } });
    fireEvent.change(screen.getByLabelText("Email (optional)"), { target: { value: "ops@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: /Salvar alterações/i }));

    await waitFor(() => {
      expect(mockUpdateMutateAsync).toHaveBeenCalledWith({
        id: "u-2",
        email: "ops@example.com",
        username: "agente-ops",
        firstName: "Agente",
        lastName: "Atualizado",
        accessProfile: "Agent",
      });
    });
  });

  it("opens Reset Password view, generates a 32-char password, and revokes previous password", async () => {
    mockResetPasswordMutateAsync.mockResolvedValueOnce({ reset: true });

    renderPage();
    fireEvent.click(screen.getByRole("button", { name: "Revogar e gerar nova senha de Agente Ops" }));

    expect(screen.getByText("Revogar e gerar nova senha — Agente Ops")).toBeInTheDocument();
    const pwdInput = screen.getByLabelText("Nova senha (32 caracteres)") as HTMLInputElement;
    expect(pwdInput.value).toHaveLength(32);
    const newPwd = pwdInput.value;

    fireEvent.click(screen.getByRole("button", { name: /Revogar senha anterior e salvar nova/i }));

    await waitFor(() => {
      expect(mockResetPasswordMutateAsync).toHaveBeenCalledWith({
        id: "u-2",
        newPassword: newPwd,
      });
    });

    await waitFor(() => {
      expect(screen.getByText(newPwd)).toBeInTheDocument();
    });
  });

  it("allows own account to change password manually or via 32-char generator", async () => {
    mockChangeMyPasswordMutateAsync.mockResolvedValueOnce({ changed: true });

    renderPage();
    fireEvent.click(screen.getByRole("button", { name: "Alterar minha senha de Marcelo Admin" }));

    expect(screen.getByText("Alterar minha senha — Marcelo Admin")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Informar senha manualmente" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Gerar senha aleatória \(32 caracteres\)/i })).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Senha atual"), { target: { value: "old-pass-123" } });
    fireEvent.change(screen.getByLabelText("Nova senha"), { target: { value: "my-custom-pass-99" } });
    fireEvent.click(screen.getByRole("button", { name: /Salvar nova senha/i }));

    await waitFor(() => {
      expect(mockChangeMyPasswordMutateAsync).toHaveBeenCalledWith({
        currentPassword: "old-pass-123",
        newPassword: "my-custom-pass-99",
      });
    });
  });

  it("requires at least email or username", async () => {
    renderPage();
    fireEvent.click(screen.getByRole("button", { name: /Adicionar/i }));
    fireEvent.click(screen.getByRole("button", { name: /Create User/i }));

    await waitFor(() => {
      expect(screen.getByText("Informe pelo menos Email ou Username")).toBeInTheDocument();
    });
    expect(mockCreateMutateAsync).not.toHaveBeenCalled();
  });
});
