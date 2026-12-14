import { useEffect, useState } from "react";
import type { FormEvent } from "react";
import { useParams } from "react-router-dom";
import { AlertCircle, Check, CheckCircle2, ClipboardPaste, Clock, Copy, KeyRound, Lock, ShieldCheck } from "lucide-react";
import { BrandLogo } from "@/components/layout/BrandLogo";
import { Button } from "@/components/ui/Button";

interface CaptureMetadata {
  organizationName: string;
  projectName: string;
  environmentName: string;
  secretName: string;
  secretType: string;
  description: string | null;
  allowRotate: boolean;
  expiresAt: string;
}

interface CaptureCompleted {
  status: string;
  secretId: string;
  secretName: string;
  version: number;
}

const ERROR_MESSAGES: Record<string, string> = {
  capture_link_not_found: "Este link de captura é inválido ou não existe.",
  capture_link_used: "Este link de captura já foi utilizado e não pode ser reutilizado.",
  capture_link_expired: "Este link de captura expirou. Solicite um novo link.",
  capture_link_used_or_expired: "Este link de captura já foi utilizado ou expirou.",
  secret_value_required: "Cole o valor do segredo antes de salvar.",
  secret_value_too_large: "O valor excede o tamanho máximo permitido (64 KB).",
  secret_name_taken: "Já existe um segredo ativo com esse nome neste ambiente.",
};

export function CaptureSecretPage() {
  const { token } = useParams<{ token: string }>();
  const [loading, setLoading] = useState(true);
  const [metadata, setMetadata] = useState<CaptureMetadata | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [value, setValue] = useState("");
  const [submitting, setSubmitting] = useState(false);
  const [submitError, setSubmitError] = useState<string | null>(null);
  const [completed, setCompleted] = useState<CaptureCompleted | null>(null);
  const [copiedId, setCopiedId] = useState(false);
  const [pasting, setPasting] = useState(false);
  const [pasteNotice, setPasteNotice] = useState<{ kind: "ok" | "error"; text: string } | null>(null);

  async function handlePasteFromClipboard() {
    if (pasting || submitting) return;
    setPasteNotice(null);
    setSubmitError(null);

    if (typeof navigator === "undefined" || !navigator.clipboard?.readText) {
      setPasteNotice({
        kind: "error",
        text: "Leitura automática da área de transferência indisponível neste navegador. Use Ctrl+V no campo acima.",
      });
      return;
    }

    setPasting(true);
    try {
      const text = await navigator.clipboard.readText();
      if (!text.trim()) {
        setPasteNotice({
          kind: "error",
          text: "A área de transferência está vazia. Copie a credencial primeiro ou cole manualmente com Ctrl+V.",
        });
        return;
      }
      setValue(text);
      setPasteNotice({
        kind: "ok",
        text: "Credencial colada no campo mascarado. Clique em Salvar no ForgeVault.",
      });
    } catch (err) {
      const name = err instanceof DOMException ? err.name : "";
      if (name === "NotAllowedError" || name === "SecurityError") {
        setPasteNotice({
          kind: "error",
          text: "Permissão de leitura da área de transferência negada pelo navegador. Você pode colar manualmente com Ctrl+V no campo acima.",
        });
      } else {
        setPasteNotice({
          kind: "error",
          text: "Não foi possível ler a área de transferência. Cole manualmente usando Ctrl+V no campo acima.",
        });
      }
    } finally {
      setPasting(false);
    }
  }

  useEffect(() => {
    let active = true;
    async function load() {
      if (!token) {
        setLoadError(ERROR_MESSAGES.capture_link_not_found);
        setLoading(false);
        return;
      }
      try {
        const res = await fetch(`/api/v1/capture-links/${encodeURIComponent(token)}`, {
          method: "GET",
          headers: { Accept: "application/json" },
          cache: "no-store",
        });
        if (!active) return;
        if (!res.ok) {
          const body = await res.json().catch(() => null);
          const code = typeof body?.error === "string" ? body.error : "capture_link_not_found";
          setLoadError(ERROR_MESSAGES[code] ?? "Não foi possível carregar este link de captura.");
          setLoading(false);
          return;
        }
        const data = (await res.json()) as CaptureMetadata;
        setMetadata(data);
      } catch {
        if (!active) return;
        setLoadError("Erro de conexão com o ForgeVault. Tente novamente.");
      } finally {
        if (active) setLoading(false);
      }
    }
    load();
    return () => {
      active = false;
    };
  }, [token]);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    if (!token || !value.trim() || submitting) return;
    setSubmitting(true);
    setSubmitError(null);
    const secretPayload = value;
    try {
      const res = await fetch(`/api/v1/capture-links/${encodeURIComponent(token)}/submit`, {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Accept: "application/json",
        },
        cache: "no-store",
        body: JSON.stringify({ value: secretPayload }),
      });
      if (!res.ok) {
        const body = await res.json().catch(() => null);
        const code = typeof body?.error === "string" ? body.error : "submit_failed";
        setSubmitError(ERROR_MESSAGES[code] ?? "Não foi possível salvar o segredo.");
        return;
      }
      const data = (await res.json()) as CaptureCompleted;
      setValue("");
      setCompleted(data);
      if (typeof window !== "undefined") {
        window.history.replaceState(null, "", "/capture/completed");
      }
    } catch {
      setSubmitError("Erro de conexão ao enviar o segredo para o ForgeVault.");
    } finally {
      setSubmitting(false);
    }
  }

  async function handleCopyId() {
    if (!completed) return;
    try {
      await navigator.clipboard.writeText(completed.secretId);
      setCopiedId(true);
      setTimeout(() => setCopiedId(false), 2000);
    } catch {
      // Ignore clipboard failures in restricted browsers
    }
  }

  return (
    <div className="min-h-screen bg-slate-950 text-slate-100 flex items-center justify-center p-4 sm:p-6">
      <div className="w-full max-w-lg rounded-2xl border border-slate-800 bg-slate-900/90 shadow-2xl p-6 sm:p-8 space-y-6">
        <div className="flex items-center justify-between gap-3 border-b border-slate-800 pb-4">
          <div className="flex items-center gap-3">
            <BrandLogo size="sm" />
          </div>
          <span className="inline-flex items-center gap-1.5 rounded-full border border-emerald-500/30 bg-emerald-500/10 px-2.5 py-1 text-xs font-medium text-emerald-300">
            <ShieldCheck className="h-3.5 w-3.5" />
            Uso único · HTTPS
          </span>
        </div>

        {loading && (
          <div className="py-10 text-center text-sm text-slate-400">
            Validando link de captura seguro...
          </div>
        )}

        {!loading && loadError && (
          <div className="rounded-xl border border-rose-500/30 bg-rose-500/10 p-4 flex items-start gap-3">
            <AlertCircle className="h-5 w-5 text-rose-400 shrink-0 mt-0.5" />
            <div className="space-y-1">
              <p className="text-sm font-medium text-rose-200">Link indisponível</p>
              <p className="text-sm text-rose-300/90">{loadError}</p>
            </div>
          </div>
        )}

        {!loading && !loadError && completed && (
          <div className="space-y-5">
            <div className="rounded-xl border border-emerald-500/30 bg-emerald-500/10 p-4 flex items-start gap-3">
              <CheckCircle2 className="h-5 w-5 text-emerald-400 shrink-0 mt-0.5" />
              <div className="space-y-1">
                <p className="text-sm font-semibold text-emerald-200">
                  Segredo salvo com criptografia no ForgeVault
                </p>
                <p className="text-xs text-emerald-300/90">
                  Este link foi invalidado automaticamente. O valor nunca é exibido novamente nesta página.
                </p>
              </div>
            </div>

            <div className="rounded-xl border border-slate-800 bg-slate-950/70 p-4 space-y-3">
              <div className="flex items-center justify-between text-xs text-slate-400">
                <span>Segredo</span>
                <span className="font-mono text-slate-200">{completed.secretName} (v{completed.version})</span>
              </div>
              <div className="space-y-1.5">
                <span className="text-xs text-slate-400 block">secretId (UUID)</span>
                <div className="flex items-center gap-2">
                  <code className="flex-1 rounded-lg bg-slate-900 border border-slate-800 px-3 py-2 text-xs font-mono text-sky-300 break-all">
                    {completed.secretId}
                  </code>
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    onClick={handleCopyId}
                    aria-label="Copiar secretId"
                  >
                    {copiedId ? <Check className="h-4 w-4 text-emerald-400" /> : <Copy className="h-4 w-4" />}
                  </Button>
                </div>
              </div>
            </div>
          </div>
        )}

        {!loading && !loadError && !completed && metadata && (
          <form onSubmit={handleSubmit} autoComplete="off" className="space-y-5">
            <div className="space-y-1">
              <h1 className="text-lg font-semibold text-white flex items-center gap-2">
                <KeyRound className="h-5 w-5 text-sky-400" />
                Captura Protegida de Credencial
              </h1>
              <p className="text-xs text-slate-400">
                Cole a credencial abaixo. O campo permanece mascarado e o valor é enviado diretamente para o ForgeVault.
              </p>
            </div>

            <div className="rounded-xl border border-slate-800 bg-slate-950/70 p-4 space-y-2 text-xs">
              <div className="flex items-center justify-between gap-2">
                <span className="text-slate-400">Destino</span>
                <span className="font-medium text-slate-200 text-right">
                  {metadata.organizationName} / {metadata.projectName} / {metadata.environmentName}
                </span>
              </div>
              <div className="flex items-center justify-between gap-2">
                <span className="text-slate-400">Nome do segredo</span>
                <span className="font-mono font-semibold text-sky-300 text-right break-all">
                  {metadata.secretName}
                </span>
              </div>
              <div className="flex items-center justify-between gap-2">
                <span className="text-slate-400">Tipo</span>
                <span className="font-mono text-slate-300">{metadata.secretType}</span>
              </div>
              <div className="flex items-center justify-between gap-2">
                <span className="text-slate-400 flex items-center gap-1">
                  <Clock className="h-3.5 w-3.5" /> Expira em
                </span>
                <span className="text-slate-300">
                  {new Date(metadata.expiresAt).toLocaleTimeString("pt-BR", {
                    hour: "2-digit",
                    minute: "2-digit",
                    second: "2-digit",
                  })}
                </span>
              </div>
            </div>

            <div className="space-y-2">
              <label htmlFor="capture-secret-value" className="block text-sm font-medium text-slate-200">
                Valor da credencial
              </label>
              <div className="flex flex-col gap-2 sm:flex-row sm:items-stretch">
                <div className="relative flex-1">
                  <Lock className="h-4 w-4 text-slate-500 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
                  <input
                    id="capture-secret-value"
                    name="capture_secret_value"
                    type="password"
                    value={value}
                    onChange={(e) => {
                      setValue(e.target.value);
                      if (pasteNotice) setPasteNotice(null);
                    }}
                    placeholder="Cole a chave aqui (Ctrl+V)"
                    autoComplete="off"
                    autoCapitalize="off"
                    autoCorrect="off"
                    spellCheck={false}
                    data-1p-ignore="true"
                    data-lpignore="true"
                    required
                    autoFocus
                    className="w-full rounded-xl border border-slate-700 bg-slate-950 pl-9 pr-3 py-2.5 text-sm text-white placeholder:text-slate-500 focus:border-sky-500 focus:outline-none focus:ring-2 focus:ring-sky-500/30"
                  />
                </div>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  disabled={pasting || submitting}
                  onClick={handlePasteFromClipboard}
                  className="shrink-0 whitespace-nowrap py-2.5"
                >
                  <ClipboardPaste className="h-4 w-4 mr-1.5" />
                  {pasting ? "Colando..." : "Colar da área de transferência"}
                </Button>
              </div>
              {pasteNotice && (
                <div
                  className={`rounded-xl border p-2.5 flex items-start gap-2 text-xs ${
                    pasteNotice.kind === "ok"
                      ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-200"
                      : "border-amber-500/30 bg-amber-500/10 text-amber-200"
                  }`}
                >
                  {pasteNotice.kind === "ok" ? (
                    <CheckCircle2 className="h-4 w-4 text-emerald-400 shrink-0 mt-0.5" />
                  ) : (
                    <AlertCircle className="h-4 w-4 text-amber-400 shrink-0 mt-0.5" />
                  )}
                  <span>{pasteNotice.text}</span>
                </div>
              )}
              <p className="text-[11px] text-slate-500">
                Por segurança, este campo nunca exibe o valor em texto claro (proteção contra captura de tela).
              </p>
            </div>

            {submitError && (
              <div className="rounded-xl border border-rose-500/30 bg-rose-500/10 p-3 flex items-start gap-2.5 text-xs text-rose-200">
                <AlertCircle className="h-4 w-4 text-rose-400 shrink-0 mt-0.5" />
                <span>{submitError}</span>
              </div>
            )}

            <Button
              type="submit"
              className="w-full"
              disabled={submitting || !value.trim()}
            >
              {submitting ? "Criptografando e salvando..." : "Salvar no ForgeVault"}
            </Button>
          </form>
        )}
      </div>
    </div>
  );
}
