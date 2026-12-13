import { useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import {
  ArrowLeft,
  Check,
  Copy,
  Eye,
  EyeOff,
  KeyRound,
  Pencil,
  Plus,
  RefreshCw,
  Save,
  Trash2,
  UserCheck,
  UserPlus,
  UserX,
  X,
} from "lucide-react";
import { Card } from "@/components/ui/Card";
import { Button } from "@/components/ui/Button";
import { Table } from "@/components/ui/Table";
import { Input } from "@/components/ui/Input";
import { Select } from "@/components/ui/Select";
import { Badge } from "@/components/ui/Badge";
import { MonoId } from "@/components/ui/MonoId";
import { Spinner } from "@/components/ui/Spinner";
import { EmptyState } from "@/components/ui/EmptyState";
import { formatDateTime, type BadgeTone } from "@/lib/format";
import {
  useCreateUser,
  useDeleteUser,
  useResetUserPassword,
  useSetUserActive,
  useUpdateUser,
  useUsers,
} from "@/hooks/useUsers";
import { useOrganizations } from "@/hooks/useOrganizations";
import { useMe } from "@/hooks/useAuth";
import { ApiError } from "@/lib/api";
import type { UserAccessProfile, UserResponse } from "@/types/api";

const PASSWORD_LENGTH = 32;
const PASSWORD_CHARSET = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^&*_-+=";

const PROFILE_OPTIONS: { value: UserAccessProfile; label: string }[] = [
  { value: "User", label: "Usuário (ReadOnly)" },
  { value: "Admin", label: "Admin (Admin)" },
  { value: "Agent", label: "Agente (somente credenciais próprias)" },
];

const PROFILE_META: Record<UserAccessProfile, { label: string; tone: BadgeTone }> = {
  Admin: { label: "Admin", tone: "success" },
  Agent: { label: "Agente", tone: "info" },
  User: { label: "Usuário", tone: "neutral" },
};

export function generateStrongPassword(length = PASSWORD_LENGTH): string {
  const charsetLen = PASSWORD_CHARSET.length;
  // Rejection sampling avoids modulo bias across the 69-char alphabet.
  const limit = Math.floor(256 / charsetLen) * charsetLen;
  const buf = new Uint8Array(length * 2);
  let out = "";
  while (out.length < length) {
    crypto.getRandomValues(buf);
    for (let i = 0; i < buf.length && out.length < length; i++) {
      if (buf[i] < limit) {
        out += PASSWORD_CHARSET[buf[i] % charsetLen];
      }
    }
  }
  return out;
}

function userLabel(u: Pick<UserResponse, "id" | "firstName" | "lastName" | "email" | "username">): string {
  return [u.firstName, u.lastName].filter(Boolean).join(" ") || u.username || u.email || u.id;
}

const createSchema = z
  .object({
    email: z
      .string()
      .trim()
      .optional()
      .refine((v) => !v || z.string().email().safeParse(v).success, "Email inválido"),
    password: z.string().min(8, "Mínimo de 8 caracteres"),
    username: z.string().trim().optional(),
    firstName: z.string().trim().optional(),
    lastName: z.string().trim().optional(),
    accessProfile: z.enum(["User", "Admin", "Agent"]),
    organizationId: z.string().optional(),
  })
  .refine((data) => Boolean(data.email || data.username), {
    message: "Informe pelo menos Email ou Username",
    path: ["username"],
  });

const editSchema = z
  .object({
    email: z
      .string()
      .trim()
      .optional()
      .refine((v) => !v || z.string().email().safeParse(v).success, "Email inválido"),
    username: z.string().trim().optional(),
    firstName: z.string().trim().optional(),
    lastName: z.string().trim().optional(),
    accessProfile: z.enum(["User", "Admin", "Agent"]),
  })
  .refine((data) => Boolean(data.email || data.username), {
    message: "Informe pelo menos Email ou Username",
    path: ["username"],
  });

type CreateFormValues = z.infer<typeof createSchema>;
type EditFormValues = z.infer<typeof editSchema>;

type ActiveView =
  | { kind: "list" }
  | { kind: "create" }
  | { kind: "edit"; user: UserResponse }
  | { kind: "reset-password"; user: UserResponse };

interface OneTimePasswordBanner {
  label: string;
  password: string;
  action: string;
}

export function UsersPage() {
  const { data: users, isLoading } = useUsers();
  const { data: organizations } = useOrganizations();
  const { data: me } = useMe();
  const createUser = useCreateUser();
  const setActive = useSetUserActive();
  const updateUser = useUpdateUser();
  const resetUserPassword = useResetUserPassword();
  const deleteUser = useDeleteUser();

  const [view, setView] = useState<ActiveView>({ kind: "list" });
  const [serverError, setServerError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [oneTimePassword, setOneTimePassword] = useState<OneTimePasswordBanner | null>(null);
  const [copiedBanner, setCopiedBanner] = useState(false);

  const [showPassword, setShowPassword] = useState(true);
  const [copiedPassword, setCopiedPassword] = useState(false);
  const [resetPasswordValue, setResetPasswordValue] = useState("");

  const [initialPassword] = useState(() => generateStrongPassword());
  const createForm = useForm<CreateFormValues>({
    resolver: zodResolver(createSchema),
    defaultValues: {
      email: "",
      password: initialPassword,
      username: "",
      firstName: "",
      lastName: "",
      accessProfile: "User",
      organizationId: "",
    },
  });

  const editForm = useForm<EditFormValues>({
    resolver: zodResolver(editSchema),
    defaultValues: {
      email: "",
      username: "",
      firstName: "",
      lastName: "",
      accessProfile: "User",
    },
  });

  const copyText = async (text: string, onCopied: (v: boolean) => void) => {
    if (!text) return;
    try {
      await navigator.clipboard.writeText(text);
      onCopied(true);
      setTimeout(() => onCopied(false), 1500);
    } catch {
      // Clipboard unavailable in non-HTTPS contexts — value stays visible for manual copy.
    }
  };

  const openCreateView = () => {
    setServerError(null);
    setNotice(null);
    setOneTimePassword(null);
    setCopiedPassword(false);
    setShowPassword(true);
    createForm.reset({
      email: "",
      password: generateStrongPassword(),
      username: "",
      firstName: "",
      lastName: "",
      accessProfile: "User",
      organizationId: "",
    });
    setView({ kind: "create" });
  };

  const openEditView = (target: UserResponse) => {
    setServerError(null);
    setNotice(null);
    setOneTimePassword(null);
    editForm.reset({
      email: target.email ?? "",
      username: target.username ?? "",
      firstName: target.firstName ?? "",
      lastName: target.lastName ?? "",
      accessProfile: target.accessProfile ?? (target.isAdmin ? "Admin" : "User"),
    });
    setView({ kind: "edit", user: target });
  };

  const openResetPasswordView = (target: UserResponse) => {
    setServerError(null);
    setNotice(null);
    setOneTimePassword(null);
    setCopiedPassword(false);
    setShowPassword(true);
    setResetPasswordValue(generateStrongPassword());
    setView({ kind: "reset-password", user: target });
  };

  const onDelete = (u: UserResponse) => {
    const label = userLabel(u);
    if (confirm(`Permanently delete "${label}"? This cannot be undone — use Deactivate instead if you just want to revoke access.`)) {
      deleteUser.mutate(u.id);
    }
  };

  const onCreate = async (values: CreateFormValues) => {
    setServerError(null);
    try {
      const created = await createUser.mutateAsync({
        email: values.email || undefined,
        password: values.password,
        username: values.username || undefined,
        firstName: values.firstName || undefined,
        lastName: values.lastName || undefined,
        accessProfile: values.accessProfile,
        organizationId: values.organizationId || undefined,
      });
      const label = userLabel(created);
      const meta = PROFILE_META[created.accessProfile] ?? PROFILE_META.User;
      setNotice(`Usuário "${label}" criado (${meta.label}).`);
      setOneTimePassword({ label, password: values.password, action: "Senha inicial criada" });
      setCopiedBanner(false);
      setView({ kind: "list" });
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to create user");
    }
  };

  const onEdit = async (values: EditFormValues) => {
    if (view.kind !== "edit") return;
    setServerError(null);
    try {
      const updated = await updateUser.mutateAsync({
        id: view.user.id,
        email: values.email ?? "",
        username: values.username ?? "",
        firstName: values.firstName ?? "",
        lastName: values.lastName ?? "",
        accessProfile: values.accessProfile,
      });
      setNotice(`Usuário "${userLabel(updated)}" atualizado.`);
      setView({ kind: "list" });
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to update user");
    }
  };

  const onResetPassword = async (e: React.FormEvent) => {
    e.preventDefault();
    if (view.kind !== "reset-password") return;
    setServerError(null);
    if (resetPasswordValue.length < 8) {
      setServerError("A nova senha precisa ter no mínimo 8 caracteres.");
      return;
    }
    try {
      await resetUserPassword.mutateAsync({ id: view.user.id, newPassword: resetPasswordValue });
      const label = userLabel(view.user);
      setNotice(`Senha de "${label}" revogada e redefinida. Todas as sessões ativas foram desconectadas.`);
      setOneTimePassword({ label, password: resetPasswordValue, action: "Nova senha gerada" });
      setResetPasswordValue("");
      setCopiedBanner(false);
      setView({ kind: "list" });
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to reset password");
    }
  };

  if (view.kind === "create") {
    return (
      <Card
        title="Novo usuário"
        actions={
          <Button type="button" variant="ghost" size="sm" onClick={() => setView({ kind: "list" })}>
            <ArrowLeft className="h-4 w-4" />
            Voltar
          </Button>
        }
      >
        <form onSubmit={createForm.handleSubmit(onCreate)} className="flex max-w-2xl flex-col gap-4">
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <Input label="First name (optional)" placeholder="Nome" {...createForm.register("firstName")} />
            <Input label="Last name (optional)" placeholder="Sobrenome" {...createForm.register("lastName")} />
          </div>

          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <Input
              label="Username"
              placeholder="usuario"
              {...createForm.register("username")}
              error={createForm.formState.errors.username?.message}
            />
            <Input
              label="Email (optional)"
              type="email"
              placeholder="dev@example.com"
              {...createForm.register("email")}
              error={createForm.formState.errors.email?.message}
            />
          </div>

          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <Select
              label="Perfil de acesso"
              options={PROFILE_OPTIONS}
              {...createForm.register("accessProfile")}
              error={createForm.formState.errors.accessProfile?.message}
            />
            <Select
              label="Organization (atribuir role inicial)"
              options={[
                { value: "", label: "— sem atribuição inicial —" },
                ...(organizations ?? []).map((o) => ({ value: o.id, label: o.name })),
              ]}
              {...createForm.register("organizationId")}
            />
          </div>

          <div className="flex flex-col gap-2">
            <Input
              label="Initial password (32 chars)"
              type={showPassword ? "text" : "password"}
              autoComplete="new-password"
              className="pr-16 font-mono text-xs"
              trailingElement={
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => copyText(createForm.getValues("password"), setCopiedPassword)}
                    className="text-slate-500 hover:text-vault-accent-bright"
                    aria-label="Copiar senha"
                    title="Copiar senha"
                  >
                    {copiedPassword ? <Check className="h-3.5 w-3.5 text-forge-cyan" /> : <Copy className="h-3.5 w-3.5" />}
                  </button>
                  <button
                    type="button"
                    onClick={() => setShowPassword((s) => !s)}
                    className="text-slate-500 hover:text-slate-200"
                    aria-label={showPassword ? "Ocultar senha" : "Mostrar senha"}
                    title={showPassword ? "Ocultar senha" : "Mostrar senha"}
                  >
                    {showPassword ? <EyeOff className="h-3.5 w-3.5" /> : <Eye className="h-3.5 w-3.5" />}
                  </button>
                </div>
              }
              {...createForm.register("password")}
              error={createForm.formState.errors.password?.message}
            />
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => {
                createForm.setValue("password", generateStrongPassword(), { shouldValidate: true, shouldDirty: true });
                setCopiedPassword(false);
              }}
              className="w-fit"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              Gerar senha (32 caracteres)
            </Button>
          </div>

          <p className="text-xs text-slate-500">
            Share this password with the user out of band — they can change it after logging in.
          </p>

          {serverError && <p role="alert" className="text-sm text-vault-danger">{serverError}</p>}

          <div className="flex flex-wrap items-center gap-2 pt-2">
            <Button type="submit" isLoading={createUser.isPending}>
              <UserPlus className="h-4 w-4" />
              Create User
            </Button>
            <Button type="button" variant="ghost" onClick={() => setView({ kind: "list" })} disabled={createUser.isPending}>
              Cancelar
            </Button>
          </div>
        </form>
      </Card>
    );
  }

  if (view.kind === "edit") {
    return (
      <Card
        title={`Editar usuário — ${userLabel(view.user)}`}
        actions={
          <Button type="button" variant="ghost" size="sm" onClick={() => setView({ kind: "list" })}>
            <ArrowLeft className="h-4 w-4" />
            Voltar
          </Button>
        }
      >
        <form onSubmit={editForm.handleSubmit(onEdit)} className="flex max-w-2xl flex-col gap-4">
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <Input label="First name (optional)" placeholder="Nome" {...editForm.register("firstName")} />
            <Input label="Last name (optional)" placeholder="Sobrenome" {...editForm.register("lastName")} />
          </div>

          <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <Input
              label="Username"
              placeholder="usuario"
              {...editForm.register("username")}
              error={editForm.formState.errors.username?.message}
            />
            <Input
              label="Email (optional)"
              type="email"
              placeholder="dev@example.com"
              {...editForm.register("email")}
              error={editForm.formState.errors.email?.message}
            />
          </div>

          <div className="max-w-sm">
            <Select
              label="Perfil de acesso"
              options={PROFILE_OPTIONS}
              {...editForm.register("accessProfile")}
              error={editForm.formState.errors.accessProfile?.message}
            />
          </div>

          {serverError && <p role="alert" className="text-sm text-vault-danger">{serverError}</p>}

          <div className="flex flex-wrap items-center gap-2 pt-2">
            <Button type="submit" isLoading={updateUser.isPending}>
              <Save className="h-4 w-4" />
              Salvar alterações
            </Button>
            {view.user.id !== me?.id && (
              <Button type="button" variant="secondary" onClick={() => openResetPasswordView(view.user)}>
                <KeyRound className="h-4 w-4" />
                Revogar e gerar nova senha
              </Button>
            )}
            <Button type="button" variant="ghost" onClick={() => setView({ kind: "list" })} disabled={updateUser.isPending}>
              Cancelar
            </Button>
          </div>
        </form>
      </Card>
    );
  }

  if (view.kind === "reset-password") {
    return (
      <Card
        title={`Revogar e gerar nova senha — ${userLabel(view.user)}`}
        actions={
          <Button type="button" variant="ghost" size="sm" onClick={() => setView({ kind: "list" })}>
            <ArrowLeft className="h-4 w-4" />
            Voltar
          </Button>
        }
      >
        <form onSubmit={onResetPassword} className="flex max-w-2xl flex-col gap-4">
          <p className="rounded-lg border border-vault-warning/40 bg-vault-warning/10 px-3 py-2 text-xs text-amber-800 dark:text-amber-200">
            Senhas são armazenadas com hash irreversível (PBKDF2) e nunca podem ser recuperadas. Ao confirmar, a senha
            anterior é revogada, todas as sessões ativas deste usuário são desconectadas e esta nova senha passa a valer
            imediatamente.
          </p>

          <div className="flex flex-col gap-2">
            <Input
              label="Nova senha (32 caracteres)"
              type={showPassword ? "text" : "password"}
              autoComplete="new-password"
              value={resetPasswordValue}
              onChange={(e) => setResetPasswordValue(e.target.value)}
              className="pr-16 font-mono text-xs"
              trailingElement={
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => copyText(resetPasswordValue, setCopiedPassword)}
                    className="text-slate-500 hover:text-vault-accent-bright"
                    aria-label="Copiar nova senha"
                    title="Copiar nova senha"
                  >
                    {copiedPassword ? <Check className="h-3.5 w-3.5 text-forge-cyan" /> : <Copy className="h-3.5 w-3.5" />}
                  </button>
                  <button
                    type="button"
                    onClick={() => setShowPassword((s) => !s)}
                    className="text-slate-500 hover:text-slate-200"
                    aria-label={showPassword ? "Ocultar senha" : "Mostrar senha"}
                    title={showPassword ? "Ocultar senha" : "Mostrar senha"}
                  >
                    {showPassword ? <EyeOff className="h-3.5 w-3.5" /> : <Eye className="h-3.5 w-3.5" />}
                  </button>
                </div>
              }
            />
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => {
                setResetPasswordValue(generateStrongPassword());
                setCopiedPassword(false);
              }}
              className="w-fit"
            >
              <RefreshCw className="h-3.5 w-3.5" />
              Gerar outra senha (32 caracteres)
            </Button>
          </div>

          {serverError && <p role="alert" className="text-sm text-vault-danger">{serverError}</p>}

          <div className="flex flex-wrap items-center gap-2 pt-2">
            <Button type="submit" variant="danger" isLoading={resetUserPassword.isPending}>
              <KeyRound className="h-4 w-4" />
              Revogar senha anterior e salvar nova
            </Button>
            <Button type="button" variant="ghost" onClick={() => setView({ kind: "list" })} disabled={resetUserPassword.isPending}>
              Cancelar
            </Button>
          </div>
        </form>
      </Card>
    );
  }

  return (
    <Card
      title="Users"
      actions={
        <Button size="sm" onClick={openCreateView}>
          <Plus className="h-4 w-4" />
          Adicionar
        </Button>
      }
    >
      <p className="mb-4 text-sm text-slate-500">
        Contas de acesso por perfil (<span className="font-medium text-slate-300">Admin</span>,{" "}
        <span className="font-medium text-slate-300">Usuário</span> e{" "}
        <span className="font-medium text-slate-300">Agente</span>). Ao selecionar uma Organization na criação, a role
        RBAC correspondente é atribuída automaticamente; permissões granulares continuam gerenciáveis em{" "}
        <span className="font-medium text-slate-300">Access &amp; Roles</span>.
      </p>

      {notice && (
        <div className="mb-4 rounded-lg border border-forge-cyan/40 bg-forge-cyan/10 px-3 py-2 text-sm text-vault-accent-bright">
          {notice}
        </div>
      )}

      {oneTimePassword && (
        <div className="mb-4 flex flex-col gap-2 rounded-lg border border-vault-warning/40 bg-vault-warning/10 p-3">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-amber-800 dark:text-amber-200">
              {oneTimePassword.action} para <strong>{oneTimePassword.label}</strong> — exibida uma única vez, copie agora:
            </span>
            <button
              type="button"
              onClick={() => setOneTimePassword(null)}
              aria-label="Fechar aviso de senha"
              className="text-slate-500 hover:text-slate-200"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <code className="break-all rounded bg-vault-bg px-2 py-1 font-mono text-xs text-slate-100">
              {oneTimePassword.password}
            </code>
            <Button
              type="button"
              size="sm"
              variant="secondary"
              onClick={() => copyText(oneTimePassword.password, setCopiedBanner)}
            >
              {copiedBanner ? <Check className="h-3.5 w-3.5 text-forge-cyan" /> : <Copy className="h-3.5 w-3.5" />}
              {copiedBanner ? "Copiada!" : "Copiar senha"}
            </Button>
          </div>
        </div>
      )}

      {isLoading ? (
        <Spinner />
      ) : !users || users.length === 0 ? (
        <EmptyState message="No users yet." />
      ) : (
        <Table<UserResponse>
          keyField="id"
          rows={users}
          columns={[
            {
              key: "email",
              header: "Name / Login",
              render: (u) => {
                const fullName = [u.firstName, u.lastName].filter(Boolean).join(" ");
                const primary = fullName || u.email || (u.username ? `@${u.username}` : u.id);
                const subtitle = [u.email, u.username ? `@${u.username}` : null].filter(Boolean).join(" · ");
                return (
                  <div>
                    <p className="text-slate-100">{primary}</p>
                    {subtitle && subtitle !== primary && <p className="text-xs text-slate-500">{subtitle}</p>}
                  </div>
                );
              },
            },
            { key: "id", header: "Identity id", render: (u) => <MonoId value={u.id} /> },
            {
              key: "accessProfile",
              header: "Perfil",
              render: (u) => {
                const profile = u.accessProfile ?? (u.isAdmin ? "Admin" : "User");
                const meta = PROFILE_META[profile] ?? PROFILE_META.User;
                return <Badge tone={meta.tone}>{meta.label}</Badge>;
              },
            },
            { key: "mfaEnabled", header: "MFA", render: (u) => <Badge tone={u.mfaEnabled ? "success" : "neutral"}>{u.mfaEnabled ? "On" : "Off"}</Badge> },
            { key: "isActive", header: "Status", render: (u) => <Badge tone={u.isActive ? "success" : "danger"}>{u.isActive ? "Active" : "Deactivated"}</Badge> },
            { key: "createdAt", header: "Created", render: (u) => formatDateTime(u.createdAt) },
            {
              key: "actions",
              header: "",
              render: (u) => {
                const label = userLabel(u);
                return (
                  <div className="flex items-center justify-end gap-2">
                    <select
                      aria-label={`Perfil de ${u.username || u.email || u.id}`}
                      value={u.accessProfile ?? (u.isAdmin ? "Admin" : "User")}
                      disabled={updateUser.isPending}
                      onChange={(e) =>
                        updateUser.mutate({ id: u.id, accessProfile: e.target.value as UserAccessProfile })
                      }
                      className="rounded-md border border-vault-surface-border bg-vault-bg px-2 py-1 text-xs text-slate-200 focus:border-forge-cyan focus:outline-none focus:ring-1 focus:ring-forge-cyan"
                    >
                      <option value="User">Usuário</option>
                      <option value="Admin">Admin</option>
                      <option value="Agent">Agente</option>
                    </select>
                    <button
                      type="button"
                      onClick={() => openEditView(u)}
                      className="rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface/60 hover:text-vault-accent-bright"
                      aria-label={`Editar ${label}`}
                      title="Editar usuário"
                    >
                      <Pencil className="h-4 w-4" />
                    </button>
                    {u.id !== me?.id && (
                      <>
                        <button
                          type="button"
                          onClick={() => openResetPasswordView(u)}
                          className="rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface/60 hover:text-amber-400"
                          aria-label={`Revogar e gerar nova senha de ${label}`}
                          title="Revogar e gerar nova senha"
                        >
                          <KeyRound className="h-4 w-4" />
                        </button>
                        <button
                          type="button"
                          disabled={setActive.isPending}
                          onClick={() => setActive.mutate({ id: u.id, active: !u.isActive })}
                          className={`rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface/60 disabled:opacity-50 ${
                            u.isActive ? "hover:text-amber-400" : "hover:text-emerald-400"
                          }`}
                          aria-label={`${u.isActive ? "Desativar" : "Reativar"} ${label}`}
                          title={u.isActive ? "Desativar usuário" : "Reativar usuário"}
                        >
                          {u.isActive ? <UserX className="h-4 w-4" /> : <UserCheck className="h-4 w-4" />}
                        </button>
                        <button
                          type="button"
                          disabled={deleteUser.isPending}
                          onClick={() => onDelete(u)}
                          className="rounded-md p-1.5 text-slate-400 transition-colors hover:bg-vault-surface/60 hover:text-vault-danger disabled:opacity-50"
                          aria-label={`Excluir ${label}`}
                          title="Excluir usuário"
                        >
                          <Trash2 className="h-4 w-4" />
                        </button>
                      </>
                    )}
                  </div>
                );
              },
            },
          ]}
        />
      )}
    </Card>
  );
}
