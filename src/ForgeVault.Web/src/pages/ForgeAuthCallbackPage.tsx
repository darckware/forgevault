import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useQueryClient } from "@tanstack/react-query";
import { ArrowLeft, Loader2, ShieldAlert } from "lucide-react";
import { BrandLogo } from "@/components/layout/BrandLogo";
import { Button } from "@/components/ui/Button";
import { apiFetch } from "@/lib/api";
import { useAuthStore } from "@/stores/authStore";
import type { LoginResponse, MeResponse } from "@/types/api";

const SSO_ERROR_MESSAGES: Record<string, string> = {
  sso_unlinked: "Esta identidade ForgeAuth não está vinculada a nenhuma conta ativa no ForgeVault.",
  sso_agent_forbidden: "Contas de agente não podem autenticar via SSO humano.",
  oidc_agent_forbidden: "Contas de agente não podem autenticar via SSO humano.",
  account_disabled: "Esta conta está desativada. Entre em contato com um administrador.",
  oidc_state_mismatch: "Sessão de autenticação SSO expirada ou inválida. Tente entrar novamente.",
  oidc_tx_missing: "Sessão de autenticação SSO expirada. Tente entrar novamente.",
  oidc_tx_invalid: "Sessão de autenticação SSO expirada. Tente entrar novamente.",
  oidc_token_exchange_failed: "Código de autorização inválido ou expirado. Tente entrar novamente.",
  oidc_provider_unreachable: "ForgeAuth indisponível no momento. Use o acesso local de emergência (R12).",
};

export function ForgeAuthCallbackPage() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const setSession = useAuthStore((s) => s.setSession);
  const setUser = useAuthStore((s) => s.setUser);
  const [error, setError] = useState<string | null>(null);
  const ranRef = useRef(false);

  useEffect(() => {
    if (ranRef.current) return;
    ranRef.current = true;

    const params = new URLSearchParams(window.location.search);
    const oauthError = params.get("error");
    const code = params.get("code");
    const state = params.get("state");

    // Scrub single-use OAuth query params from the address bar and history immediately.
    window.history.replaceState(null, "", "/auth/forgeauth/callback");

    // Never render raw `?error_description=` from the URL bar (prevents content spoofing).
    if (oauthError) {
      setError("Não foi possível concluir o login via ForgeAuth. Tente novamente ou use o acesso local de emergência (R12).");
      return;
    }

    if (!code || !state) {
      setError("Parâmetros de autenticação ausentes. Tente entrar novamente.");
      return;
    }

    fetch("/api/v1/auth/forgeauth/exchange", {
      method: "POST",
      credentials: "include",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ code, state }),
    })
      .then(async (res) => {
        const body = (await res.json().catch(() => ({}))) as Partial<LoginResponse> & { error?: string };
        if (!res.ok || !body.accessToken || !body.refreshToken || !body.expiresAt) {
          const errCode = typeof body.error === "string" ? body.error : "";
          throw new Error(SSO_ERROR_MESSAGES[errCode] ?? "Não foi possível concluir o login via ForgeAuth.");
        }
        setSession({
          accessToken: body.accessToken,
          refreshToken: body.refreshToken,
          expiresAt: body.expiresAt,
        });
        const me = await apiFetch<MeResponse>("/api/v1/auth/me");
        qc.setQueryData(["me"], me);
        setUser(me);
        navigate("/overview", { replace: true });
      })
      .catch((err: unknown) => {
        useAuthStore.getState().clear();
        setError(err instanceof Error ? err.message : "Não foi possível concluir o login via ForgeAuth.");
      });
  }, [navigate, qc, setSession, setUser]);

  return (
    <div className="flex min-h-dvh items-center justify-center bg-vault-bg p-6 text-slate-200">
      <div className="w-full max-w-sm rounded-xl border border-vault-surface-border bg-vault-surface-dim p-8 text-center shadow-2xl shadow-black/30">
        <div className="mb-6 flex justify-center">
          <BrandLogo size="lg" />
        </div>
        {error ? (
          <div className="flex flex-col items-center gap-4">
            <ShieldAlert className="h-9 w-9 text-vault-danger" />
            <p role="alert" className="text-sm text-vault-danger">
              {error}
            </p>
            <Button
              type="button"
              variant="secondary"
              className="w-full justify-center gap-2"
              onClick={() => navigate("/login", { replace: true })}
            >
              <ArrowLeft className="h-4 w-4" />
              Voltar ao login
            </Button>
          </div>
        ) : (
          <div className="flex flex-col items-center gap-3 py-4" role="status">
            <Loader2 className="h-7 w-7 animate-spin text-vault-accent-bright" />
            <p className="text-sm text-slate-400">Validando autenticação com o ForgeAuth…</p>
          </div>
        )}
      </div>
    </div>
  );
}
