import { useState } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Check, Copy, Eye, EyeOff, RefreshCw, UserPlus } from "lucide-react";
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
import { useCreateUser, useDeleteUser, useSetUserActive, useUpdateUser, useUsers } from "@/hooks/useUsers";
import { useOrganizations } from "@/hooks/useOrganizations";
import { useMe } from "@/hooks/useAuth";
import { ApiError } from "@/lib/api";
import type { UserAccessProfile, UserResponse } from "@/types/api";

const PASSWORD_LENGTH = 32;
const PASSWORD_CHARSET = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^&*_-+=";

const PROFILE_OPTIONS: { value: UserAccessProfile; label: string }[] = [
  { value: "User", label: "Usuário (ReadOnly)" },
  { value: "Admin", label: "Admin (Admin)" },
  { value: "Agent", label: "Agente (Agent)" },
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

const schema = z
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

type FormValues = z.infer<typeof schema>;

export function UsersPage() {
  const { data: users, isLoading } = useUsers();
  const { data: organizations } = useOrganizations();
  const { data: me } = useMe();
  const createUser = useCreateUser();
  const setActive = useSetUserActive();
  const updateUser = useUpdateUser();
  const deleteUser = useDeleteUser();
  const [serverError, setServerError] = useState<string | null>(null);
  const [createdNotice, setCreatedNotice] = useState<string | null>(null);
  const [showPassword, setShowPassword] = useState(true);
  const [copiedPassword, setCopiedPassword] = useState(false);

  const onDelete = (u: UserResponse) => {
    const label = [u.firstName, u.lastName].filter(Boolean).join(" ") || u.email || u.username || u.id;
    if (confirm(`Permanently delete "${label}"? This cannot be undone — use Deactivate instead if you just want to revoke access.`)) {
      deleteUser.mutate(u.id);
    }
  };

  const [initialPassword] = useState(() => generateStrongPassword());
  const {
    register,
    handleSubmit,
    reset,
    setValue,
    getValues,
    formState: { errors },
  } = useForm<FormValues>({
    resolver: zodResolver(schema),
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

  const handleGeneratePassword = () => {
    setValue("password", generateStrongPassword(), { shouldValidate: true, shouldDirty: true });
    setCopiedPassword(false);
  };

  const handleCopyPassword = async () => {
    const current = getValues("password");
    if (!current) return;
    try {
      await navigator.clipboard.writeText(current);
      setCopiedPassword(true);
      setTimeout(() => setCopiedPassword(false), 1500);
    } catch {
      // Clipboard unavailable in non-HTTPS contexts — input stays visible for manual copy.
    }
  };

  const onCreate = async (values: FormValues) => {
    setServerError(null);
    setCreatedNotice(null);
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
      const label = [created.firstName, created.lastName].filter(Boolean).join(" ") || created.username || created.email || created.id;
      setCreatedNotice(`Usuário "${label}" criado (${PROFILE_META[created.accessProfile].label}).`);
      reset({
        email: "",
        password: generateStrongPassword(),
        username: "",
        firstName: "",
        lastName: "",
        accessProfile: values.accessProfile,
        organizationId: values.organizationId ?? "",
      });
    } catch (err) {
      setServerError(err instanceof ApiError ? (err.body?.error ?? err.message) : "Failed to create user");
    }
  };

  return (
    <div className="grid grid-cols-1 gap-6 xl:grid-cols-[minmax(0,1fr)_380px]">
      <Card title="Users">
        <p className="mb-4 text-sm text-slate-500">
          Contas de acesso por perfil (<span className="font-medium text-slate-300">Admin</span>,{" "}
          <span className="font-medium text-slate-300">Usuário</span> e{" "}
          <span className="font-medium text-slate-300">Agente</span>). Ao selecionar uma Organization na criação, a role
          RBAC correspondente é atribuída automaticamente; permissões granulares continuam gerenciáveis em{" "}
          <span className="font-medium text-slate-300">Access &amp; Roles</span>.
        </p>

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
                render: (u) => (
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
                    {u.id !== me?.id && (
                      <>
                        <Button
                          size="sm"
                          variant={u.isActive ? "danger" : "secondary"}
                          isLoading={setActive.isPending}
                          onClick={() => setActive.mutate({ id: u.id, active: !u.isActive })}
                        >
                          {u.isActive ? "Deactivate" : "Reactivate"}
                        </Button>
                        <Button size="sm" variant="danger" isLoading={deleteUser.isPending} onClick={() => onDelete(u)}>
                          Delete
                        </Button>
                      </>
                    )}
                  </div>
                ),
              },
            ]}
          />
        )}
      </Card>

      <Card title="New User" className="h-fit">
        <form onSubmit={handleSubmit(onCreate)} className="flex flex-col gap-3">
          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
            <Input label="First name (optional)" placeholder="Lia" {...register("firstName")} />
            <Input label="Last name (optional)" placeholder="Agente" {...register("lastName")} />
          </div>

          <Input
            label="Username"
            placeholder="lia-agente"
            {...register("username")}
            error={errors.username?.message}
          />

          <Input
            label="Email (optional)"
            type="email"
            placeholder="dev@example.com"
            {...register("email")}
            error={errors.email?.message}
          />

          <Select
            label="Perfil de acesso"
            options={PROFILE_OPTIONS}
            {...register("accessProfile")}
            error={errors.accessProfile?.message}
          />

          <Select
            label="Organization (atribuir role inicial)"
            options={[
              { value: "", label: "— sem atribuição inicial —" },
              ...(organizations ?? []).map((o) => ({ value: o.id, label: o.name })),
            ]}
            {...register("organizationId")}
          />

          <div className="flex flex-col gap-1.5">
            <Input
              label="Initial password (32 chars)"
              type={showPassword ? "text" : "password"}
              className="font-mono text-xs pr-16"
              trailingElement={
                <div className="flex items-center gap-1.5">
                  <button
                    type="button"
                    onClick={handleCopyPassword}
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
              {...register("password")}
              error={errors.password?.message}
            />
            <Button type="button" variant="secondary" size="sm" onClick={handleGeneratePassword} className="w-fit">
              <RefreshCw className="h-3.5 w-3.5" />
              Gerar senha (32 caracteres)
            </Button>
          </div>

          <p className="text-xs text-slate-500">
            Share this password with the user out of band — they can change it after logging in.
          </p>

          {serverError && <p role="alert" className="text-sm text-vault-danger">{serverError}</p>}
          {createdNotice && <p className="text-sm text-vault-accent-bright">{createdNotice}</p>}

          <Button type="submit" isLoading={createUser.isPending} className="mt-1">
            <UserPlus className="h-4 w-4" />
            Create User
          </Button>
        </form>
      </Card>
    </div>
  );
}
