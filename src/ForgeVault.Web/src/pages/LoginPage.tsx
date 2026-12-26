import { useEffect, useRef, useState } from "react";
import type { ClipboardEvent, KeyboardEvent } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useLocation, useNavigate } from "react-router-dom";
import { AnimatePresence, motion } from "framer-motion";
import ReCAPTCHA from "react-google-recaptcha";
import {
  AlertCircle,
  ArrowLeft,
  CheckCircle2,
  ChevronDown,
  ChevronUp,
  Database,
  Eye,
  EyeOff,
  Fingerprint,
  KeyRound,
  Lock,
  ScrollText,
  Shield,
  ShieldCheck,
  Users,
} from "lucide-react";
import { Input } from "@/components/ui/Input";
import { Button } from "@/components/ui/Button";
import { BrandLogo } from "@/components/layout/BrandLogo";
import { ApiError } from "@/lib/api";
import { useTheme } from "@/lib/theme";
import { useLogin } from "@/hooks/useAuth";
import { getRememberMe, setRememberMe } from "@/stores/authStore";

const credentialsSchema = z.object({
  // No .email() format check — the backend accepts a User's Username (M15) here too
  // (AuthService.LoginAsync), so any non-empty identifier is valid at this layer.
  email: z.string().min(1, "Informe seu email ou usuário"),
  password: z.string().min(1, "Informe sua senha"),
});
type CredentialsValues = z.infer<typeof credentialsSchema>;

const LOGIN_ERROR_MESSAGES: Record<string, string> = {
  invalid_credentials: "Email/usuário ou senha inválidos. Verifique os dados e tente novamente.",
  account_disabled: "Esta conta está desativada. Entre em contato com um administrador.",
  recaptcha_failed: "Não foi possível validar o reCAPTCHA. Marque a caixa novamente e tente de novo.",
  invalid_mfa_code: "Código de verificação inválido. Confira o código de 6 dígitos e tente novamente.",
  invalid_mfa_challenge: "Sessão de verificação expirada. Entre novamente.",
  mfa_required: "Verificação em duas etapas obrigatória para esta conta.",
};

export function formatLoginError(err: unknown): string {
  if (err instanceof ApiError) {
    if (err.status === 429) {
      return "Muitas tentativas de login. Aguarde alguns instantes antes de tentar novamente.";
    }
    const code = typeof err.body?.error === "string" ? err.body.error : undefined;
    if (code && LOGIN_ERROR_MESSAGES[code]) {
      return LOGIN_ERROR_MESSAGES[code];
    }
    if (err.status >= 500) {
      return "Serviço temporariamente indisponível. Tente novamente em instantes.";
    }
  }
  return "Não foi possível entrar. Verifique sua conexão e tente novamente.";
}

const RECAPTCHA_SITE_KEY = import.meta.env.VITE_RECAPTCHA_SITE_KEY;
const OTP_LENGTH = 6;

// Segmented 6-box code entry — the same shape Google's own sign-in verification step uses,
// rather than one plain text field. Supports paste (splits the pasted string across boxes)
// and backspace-to-previous-box navigation.
function OtpInput({ value, onChange, autoFocus }: { value: string; onChange: (value: string) => void; autoFocus?: boolean }) {
  const inputRefs = useRef<(HTMLInputElement | null)[]>([]);
  const digits = Array.from({ length: OTP_LENGTH }, (_, i) => value[i] ?? "");

  const setDigit = (index: number, raw: string) => {
    const digit = raw.replace(/\D/g, "").slice(-1);
    const next = digits.slice();
    next[index] = digit;
    onChange(next.join("").replace(/\s+$/, ""));
    if (digit && index < OTP_LENGTH - 1) {
      inputRefs.current[index + 1]?.focus();
    }
  };

  const handleKeyDown = (index: number, e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === "Backspace" && !digits[index] && index > 0) {
      inputRefs.current[index - 1]?.focus();
    }
  };

  const handlePaste = (e: ClipboardEvent<HTMLInputElement>) => {
    const pasted = e.clipboardData.getData("text").replace(/\D/g, "").slice(0, OTP_LENGTH);
    if (!pasted) return;
    e.preventDefault();
    onChange(pasted);
    inputRefs.current[Math.min(pasted.length, OTP_LENGTH - 1)]?.focus();
  };

  return (
    <div className="flex justify-center gap-1.5 sm:gap-2">
      {digits.map((digit, i) => (
        <input
          key={i}
          ref={(el) => {
            inputRefs.current[i] = el;
          }}
          type="text"
          inputMode="numeric"
          autoComplete={i === 0 ? "one-time-code" : "off"}
          autoFocus={autoFocus && i === 0}
          maxLength={1}
          value={digit}
          onChange={(e) => setDigit(i, e.target.value)}
          onKeyDown={(e) => handleKeyDown(i, e)}
          onPaste={handlePaste}
          className="h-11 w-9 rounded-lg border border-vault-surface-border bg-vault-bg text-center font-mono text-lg text-slate-100 focus:border-forge-cyan focus:outline-none focus:ring-1 focus:ring-forge-cyan sm:h-12 sm:w-10"
        />
      ))}
    </div>
  );
}

/** Deterministic rising-glint field (golden-angle spread so positions never clump or reshuffle),
 * mirroring ForgeRouter's continuous ambient motion in ForgeVault's cyan/purple brand palette. */
const AUTH_RISERS = Array.from({ length: 16 }, (_, i) => ({
  left: `${(i * 137.5) % 100}%`,
  size: 2 + ((i * 7) % 3),
  duration: 8 + ((i * 13) % 7),
  delay: (i * 1.9) % 9,
  cyan: i % 2 === 0,
}));

const CRYPTO_STREAMS = [
  { left: "6%", label: "AES-256-GCM", duration: 19, delay: 0 },
  { left: "18%", label: "0x9F4A·DEK", duration: 23, delay: 4.5 },
  { left: "31%", label: "ARGON2ID", duration: 21, delay: 2 },
  { left: "43%", label: "JWT·HS256", duration: 25, delay: 7 },
  { left: "12%", label: "TOTP·SHA1", duration: 22, delay: 10 },
  { left: "37%", label: "HMAC·TAG", duration: 20, delay: 13 },
];

const SECURITY_STAGES = [
  {
    id: "data",
    pill: "Dados",
    icon: Database,
    title: "Criptografia de Dados",
    protocol: "AES-256-GCM · Envelope DEK",
    inputLabel: "DATABASE_URL",
    inputPreview: "postgres://prod-db:5432/vault",
    outputLabel: "CIPHERTEXT + AUTH TAG",
    outputPreview: "enc:v4:9f4a81c2e7b0...4d8e·GCM",
    status: "DEK protegida pela Master Key",
    accent: "text-forge-cyan",
    badgeBg: "border-forge-cyan/35 bg-forge-cyan/10 text-forge-cyan",
  },
  {
    id: "password",
    pill: "Senha",
    icon: Fingerprint,
    title: "Proteção de Senhas",
    protocol: "Argon2id · Salt único + MFA",
    inputLabel: "CREDENCIAL DE ACESSO",
    inputPreview: "••••••••••••••••••••••••••••",
    outputLabel: "HASH DERIVADO + TOTP",
    outputPreview: "$argon2id$v=19$m=65536$t=3$...",
    status: "Zero senha em texto puro",
    accent: "text-vault-accent-bright",
    badgeBg: "border-forge-purple/40 bg-forge-purple/15 text-vault-accent-bright",
  },
  {
    id: "token",
    pill: "Token",
    icon: KeyRound,
    title: "Emissão de Tokens",
    protocol: "Scoped Lease · RBAC + Audit",
    inputLabel: "TOKEN DE SERVIÇO / JWT",
    inputPreview: "fv_sa_8b2d••••••••••••9xK2",
    outputLabel: "ASSINATURA + ESCOPO ATIVO",
    outputPreview: "sub:agent · scope:env · ttl:15m",
    status: "Revogação instantânea auditada",
    accent: "text-emerald-400",
    badgeBg: "border-emerald-500/35 bg-emerald-500/10 text-emerald-400",
  },
] as const;

/** Continuous zero-trust security pipeline card illustrating live protection of Data, Passwords, and Tokens. */
function SecurityPipelineShowcase() {
  const [stageIndex, setStageIndex] = useState(0);

  useEffect(() => {
    const timer = window.setInterval(() => {
      setStageIndex((prev) => (prev + 1) % SECURITY_STAGES.length);
    }, 3600);
    return () => window.clearInterval(timer);
  }, []);

  const stage = SECURITY_STAGES[stageIndex];
  const StageIcon = stage.icon;

  return (
    <div className="mt-6 overflow-hidden rounded-xl border border-vault-surface-border/90 bg-vault-surface-dim/85 p-4 shadow-xl shadow-black/25 backdrop-blur-md">
      {/* Header row with stage selector pills */}
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <span className="relative flex h-2 w-2">
            <span className="absolute inline-flex h-full w-full animate-ping rounded-full bg-forge-cyan opacity-75" />
            <span className="relative inline-flex h-2 w-2 rounded-full bg-forge-cyan" />
          </span>
          <span className="font-mono text-[11px] font-medium uppercase tracking-wider text-slate-400">
            Zero-Trust Pipeline
          </span>
        </div>

        <div className="flex items-center gap-1">
          {SECURITY_STAGES.map((item, idx) => (
            <button
              key={item.id}
              type="button"
              onClick={() => setStageIndex(idx)}
              className={`rounded-full px-2.5 py-0.5 text-[11px] font-medium transition-colors ${
                idx === stageIndex
                  ? "border border-forge-cyan/40 bg-forge-cyan/15 text-forge-cyan"
                  : "border border-transparent text-slate-500 hover:text-slate-300"
              }`}
            >
              {item.pill}
            </button>
          ))}
        </div>
      </div>

      {/* Animated data -> shield -> sealed output flow */}
      <div className="relative mt-3.5 grid grid-cols-[1fr_auto_1fr] items-center gap-3">
        {/* Left node: incoming secret / password / token */}
        <AnimatePresence mode="wait">
          <motion.div
            key={`in-${stage.id}`}
            initial={{ opacity: 0, x: -10 }}
            animate={{ opacity: 1, x: 0 }}
            exit={{ opacity: 0, x: 8 }}
            transition={{ duration: 0.35 }}
            className="min-w-0 rounded-lg border border-vault-surface-border/80 bg-vault-bg/80 px-3 py-2"
          >
            <p className="truncate font-mono text-[10px] uppercase tracking-wider text-slate-500">{stage.inputLabel}</p>
            <p className="mt-1 truncate font-mono text-xs text-slate-200">{stage.inputPreview}</p>
          </motion.div>
        </AnimatePresence>

        {/* Center animated cryptographic shield core with traveling packets */}
        <div className="relative flex items-center justify-center px-1">
          <div className="relative flex h-12 w-12 items-center justify-center">
            {/* Soft rotating ring */}
            <motion.div
              className="absolute inset-0 rounded-full border border-dashed border-forge-cyan/50"
              animate={{ rotate: 360 }}
              transition={{ duration: 10, repeat: Infinity, ease: "linear" }}
            />
            {/* Breathing shield halo */}
            <motion.div
              className="absolute inset-1 rounded-full bg-forge-purple/25 blur-sm"
              animate={{ scale: [0.9, 1.2, 0.9], opacity: [0.45, 0.9, 0.45] }}
              transition={{ duration: 2.2, repeat: Infinity, ease: "easeInOut" }}
            />
            <div className="relative flex h-9 w-9 items-center justify-center rounded-full border border-forge-purple/50 bg-vault-bg shadow-inner">
              <StageIcon className={`h-4 w-4 ${stage.accent}`} />
            </div>
          </div>

          {/* Traveling packet left -> right */}
          <motion.span
            className="pointer-events-none absolute left-0 top-1/2 h-1.5 w-1.5 -translate-y-1/2 rounded-full bg-forge-cyan shadow-[0_0_8px_2px_rgba(6,182,212,0.8)]"
            animate={{ x: [-18, 56], opacity: [0, 1, 1, 0] }}
            transition={{ duration: 1.8, repeat: Infinity, ease: "easeInOut" }}
          />
        </div>

        {/* Right node: encrypted / hashed / signed output */}
        <AnimatePresence mode="wait">
          <motion.div
            key={`out-${stage.id}`}
            initial={{ opacity: 0, x: 10 }}
            animate={{ opacity: 1, x: 0 }}
            exit={{ opacity: 0, x: -8 }}
            transition={{ duration: 0.35 }}
            className="relative min-w-0 overflow-hidden rounded-lg border border-forge-purple/35 bg-vault-bg/90 px-3 py-2"
          >
            {/* Subtle laser scan sweep */}
            <motion.div
              className="pointer-events-none absolute inset-y-0 w-10 bg-gradient-to-r from-transparent via-forge-cyan/15 to-transparent"
              animate={{ x: ["-40%", "260%"] }}
              transition={{ duration: 2.4, repeat: Infinity, ease: "linear" }}
            />
            <p className="truncate font-mono text-[10px] uppercase tracking-wider text-slate-500">{stage.outputLabel}</p>
            <p className={`mt-1 truncate font-mono text-xs ${stage.accent}`}>{stage.outputPreview}</p>
          </motion.div>
        </AnimatePresence>
      </div>

      {/* Footer status bar + animated progress */}
      <div className="mt-3 flex items-center justify-between gap-2 text-[11px]">
        <div className="flex items-center gap-1.5 text-slate-300">
          <Shield className="h-3.5 w-3.5 text-vault-accent-bright" />
          <span className="font-medium">{stage.title}</span>
          <span className="text-slate-500">·</span>
          <span className="font-mono text-[10px] text-slate-400">{stage.protocol}</span>
        </div>
        <span className={`inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[10px] font-medium ${stage.badgeBg}`}>
          <CheckCircle2 className="h-3 w-3" />
          {stage.status}
        </span>
      </div>

      <div className="mt-2.5 h-0.5 w-full overflow-hidden rounded-full bg-vault-surface-border/60">
        <motion.div
          key={`bar-${stage.id}`}
          className="h-full bg-gradient-to-r from-forge-purple via-forge-cyan to-emerald-400"
          initial={{ width: "0%" }}
          animate={{ width: "100%" }}
          transition={{ duration: 3.6, ease: "linear" }}
        />
      </div>
    </div>
  );
}

/** Official ForgeVault v1.1 login backdrop with continuous ambient motion (matching ForgeRouter):
 * softly veiled vector shield/lock artwork + panning grid + drifting brand orbs +
 * counter-rotating vault-dial rings + rising glints on desktop; clean subtle canvas on mobile. */
function VaultBackdrop() {
  return (
    <div className="pointer-events-none absolute inset-0 overflow-hidden bg-vault-bg" aria-hidden="true">
      {/* Official v1.1 vector artwork, softly veiled so marketing copy stays 100% legible */}
      <div className="hidden h-full w-full bg-[url('/login-bg-light.svg')] bg-cover bg-center bg-no-repeat opacity-[0.12] blur-[0.5px] dark:bg-[url('/login-bg-dark.svg')] dark:opacity-[0.15] lg:block" />

      {/* Slow-panning purple/cyan grid */}
      <motion.div
        className="absolute -inset-[100%] opacity-[0.28] dark:opacity-[0.34]"
        style={{
          backgroundImage:
            "linear-gradient(rgba(124,58,237,0.14) 1px, transparent 1px), linear-gradient(90deg, rgba(6,182,212,0.12) 1px, transparent 1px)",
          backgroundSize: "56px 56px",
          maskImage: "radial-gradient(ellipse 70% 60% at 38% 48%, black 28%, transparent 75%)",
          WebkitMaskImage: "radial-gradient(ellipse 70% 60% at 38% 48%, black 28%, transparent 75%)",
        }}
        animate={{ x: [0, 56], y: [0, 56] }}
        transition={{ duration: 14, repeat: Infinity, ease: "linear" }}
      />

      {/* Counter-rotating concentric vault-dial rings + security pulse wave (desktop) */}
      <div className="absolute left-[28%] top-1/2 hidden -translate-x-1/2 -translate-y-1/2 opacity-[0.18] dark:opacity-[0.24] lg:block">
        {[460, 340, 230].map((size, i) => (
          <motion.div
            key={size}
            className="absolute rounded-full border"
            style={{
              width: size,
              height: size,
              left: -size / 2,
              top: -size / 2,
              borderColor: i === 1 ? "rgba(6,182,212,0.45)" : "rgba(124,58,237,0.45)",
              borderStyle: i === 1 ? "dashed" : "solid",
            }}
            animate={{ rotate: i % 2 === 0 ? 360 : -360 }}
            transition={{ duration: 42 + i * 18, repeat: Infinity, ease: "linear" }}
          />
        ))}
        {/* Soft expanding encryption radar pulse */}
        <motion.div
          className="absolute rounded-full border border-forge-cyan/50"
          style={{ width: 220, height: 220, left: -110, top: -110 }}
          animate={{ scale: [0.6, 2.3], opacity: [0.55, 0] }}
          transition={{ duration: 4.5, repeat: Infinity, ease: "easeOut" }}
        />
      </div>

      {/* Subtle floating cryptographic protocol tokens (desktop) */}
      <div className="hidden lg:block">
        {CRYPTO_STREAMS.map((s) => (
          <motion.span
            key={s.label}
            className="absolute font-mono text-[10px] tracking-widest text-forge-cyan/25 dark:text-forge-cyan/20"
            style={{ left: s.left, bottom: -24 }}
            animate={{ y: ["0vh", "-96vh"], opacity: [0, 0.55, 0.35, 0] }}
            transition={{ duration: s.duration, delay: s.delay, repeat: Infinity, ease: "linear" }}
          >
            {s.label}
          </motion.span>
        ))}
      </div>

      {/* Three drifting ambient glow orbs (cyan, purple, blue) */}
      <motion.div
        className="absolute h-[32rem] w-[32rem] rounded-full bg-forge-cyan/15 blur-[110px] dark:bg-forge-cyan/20"
        style={{ top: "-12%", left: "-8%" }}
        animate={{ x: [0, 90, 20, 0], y: [0, 50, 110, 0] }}
        transition={{ duration: 26, repeat: Infinity, ease: "easeInOut" }}
      />
      <motion.div
        className="absolute h-[28rem] w-[28rem] rounded-full bg-forge-purple/15 blur-[100px] dark:bg-forge-purple/20"
        style={{ bottom: "-14%", right: "-6%" }}
        animate={{ x: [0, -80, -20, 0], y: [0, -60, -120, 0] }}
        transition={{ duration: 30, repeat: Infinity, ease: "easeInOut" }}
      />
      <motion.div
        className="absolute h-[18rem] w-[18rem] rounded-full bg-forge-blue/15 blur-[90px]"
        style={{ top: "55%", left: "44%" }}
        animate={{ x: [0, -60, 40, 0], y: [0, 40, -50, 0], scale: [1, 1.15, 0.95, 1] }}
        transition={{ duration: 22, repeat: Infinity, ease: "easeInOut" }}
      />

      {/* Rising ambient glints */}
      {AUTH_RISERS.map((g, i) => (
        <motion.span
          key={i}
          className="absolute rounded-full"
          style={{
            left: g.left,
            bottom: -8,
            width: g.size,
            height: g.size,
            backgroundColor: g.cyan ? "#06B6D4" : "#A78BFA",
            boxShadow: g.cyan
              ? "0 0 6px 1px rgba(6,182,212,0.55)"
              : "0 0 6px 1px rgba(167,139,250,0.55)",
          }}
          animate={{ y: ["0vh", "-92vh"], opacity: [0, 0.85, 0.45, 0] }}
          transition={{ duration: g.duration, delay: g.delay, repeat: Infinity, ease: "linear" }}
        />
      ))}

      {/* Soft readability veil over the left marketing copy and right form */}
      <div className="absolute inset-0 bg-gradient-to-r from-vault-bg/80 via-vault-bg/50 to-vault-bg/85" />
    </div>
  );
}

const PILLARS = [
  { icon: Lock, title: "Envelope encryption", text: "AES-256-GCM por versão, chave protegida por uma Master Key própria." },
  { icon: Users, title: "RBAC hierárquico", text: "Organization → Project → Environment, com herança de permissão." },
  { icon: ScrollText, title: "Auditoria completa", text: "Toda leitura e escrita fica registrada — nunca o valor do secret." },
];

export function LoginPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const { resolvedTheme } = useTheme();
  const rawFrom = (location.state as { from?: { pathname: string } } | null)?.from?.pathname;
  const from = typeof rawFrom === "string" && rawFrom.startsWith("/") && !rawFrom.startsWith("//") ? rawFrom : "/overview";

  // "credentials" -> "mfa" is a real step change, not a field that appears in place — same
  // shape as Google's own sign-in flow (email/password, then a separate verification-code
  // screen). Step 1 returns a short-lived signed mfaChallengeToken so step 2 neither
  // holds the plaintext password in React state nor bypasses reCAPTCHA with an arbitrary code.
  const [step, setStep] = useState<"credentials" | "mfa">("credentials");
  const [mfaChallengeToken, setMfaChallengeToken] = useState<string | null>(null);
  const [otp, setOtp] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [rememberMe, setRememberMeChecked] = useState(getRememberMe);
  const [recaptchaToken, setRecaptchaToken] = useState<string | null>(null);
  const [serverError, setServerError] = useState<string | null>(null);
  const recaptchaRef = useRef<ReCAPTCHA>(null);
  const login = useLogin();

  const [ssoEnabled, setSsoEnabled] = useState(false);
  const [ssoIssuer, setSsoIssuer] = useState<string | null>(null);
  const [runtimeRecaptchaSiteKey, setRuntimeRecaptchaSiteKey] = useState<string | null>(null);
  const [showLocalForm, setShowLocalForm] = useState(true);
  const [ssoPending, setSsoPending] = useState(false);

  const effectiveRecaptchaSiteKey = runtimeRecaptchaSiteKey || RECAPTCHA_SITE_KEY || "";

  useEffect(() => {
    let active = true;
    fetch("/api/v1/auth/forgeauth/config", { credentials: "include" })
      .then((res) => (res.ok ? res.json() : null))
      .then((data: { enabled?: boolean; issuer?: string | null; recaptchaSiteKey?: string | null } | null) => {
        if (!active || !data) return;
        if (typeof data.recaptchaSiteKey === "string" && data.recaptchaSiteKey.trim()) {
          setRuntimeRecaptchaSiteKey(data.recaptchaSiteKey.trim());
        }
        if (data.enabled && data.issuer) {
          setSsoEnabled(true);
          setSsoIssuer(data.issuer);
          setShowLocalForm(false);
        }
      })
      .catch(() => {
        // Falha silenciosa: mantém o acesso local de emergência (R12) visível.
      });
    return () => {
      active = false;
    };
  }, []);

  const handleForgeAuthLogin = async () => {
    if (ssoPending || !ssoIssuer) return;
    setServerError(null);
    setSsoPending(true);
    try {
      setRememberMe(rememberMe);
      const res = await fetch("/api/v1/auth/forgeauth/start", {
        method: "POST",
        credentials: "include",
      });
      const body = (await res.json().catch(() => ({}))) as { authorizeUrl?: string; error?: string };
      if (!res.ok || !body.authorizeUrl) {
        throw new Error("Não foi possível iniciar o login com o ForgeAuth. Use o acesso local de emergência (R12).");
      }
      const target = new URL(body.authorizeUrl);
      const expected = new URL(ssoIssuer);
      const isLoopback = target.hostname === "localhost" || target.hostname === "127.0.0.1" || target.hostname === "[::1]";
      const allowedScheme = target.protocol === "https:" || (target.protocol === "http:" && isLoopback);
      if (!allowedScheme || target.username || target.password || target.origin !== expected.origin || target.pathname !== "/oauth/authorize") {
        throw new Error("URL de autorização do ForgeAuth inválida.");
      }
      window.location.assign(target.toString());
    } catch (err) {
      setServerError(err instanceof Error ? err.message : "Não foi possível iniciar o login com o ForgeAuth.");
      setSsoPending(false);
    }
  };

  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<CredentialsValues>({ resolver: zodResolver(credentialsSchema) });

  const attemptCredentialsLogin = async (credentials: CredentialsValues) => {
    setServerError(null);
    try {
      // Set before the login mutation so setSession's persisted write already lands in the
      // right storage — no second write or page reload needed for the choice to take effect.
      setRememberMe(rememberMe);
      await login.mutateAsync({ ...credentials, recaptchaToken });
      navigate(from, { replace: true });
    } catch (err) {
      recaptchaRef.current?.reset();
      setRecaptchaToken(null);
      if (err instanceof ApiError) {
        const code = err.body?.error;
        const challenge = typeof err.body?.mfaChallengeToken === "string" ? err.body.mfaChallengeToken : null;
        if (code === "mfa_required" && challenge) {
          reset();
          setMfaChallengeToken(challenge);
          setStep("mfa");
          setOtp("");
          setServerError(null);
        } else {
          setServerError(formatLoginError(err));
        }
      } else {
        setServerError(formatLoginError(err));
      }
    }
  };

  const attemptMfaLogin = async (challengeToken: string, mfaCode: string) => {
    setServerError(null);
    try {
      setRememberMe(rememberMe);
      await login.mutateAsync({ mfaChallengeToken: challengeToken, mfaCode });
      setMfaChallengeToken(null);
      navigate(from, { replace: true });
    } catch (err) {
      if (err instanceof ApiError && err.body?.error === "invalid_mfa_challenge") {
        setStep("credentials");
        setMfaChallengeToken(null);
        setOtp("");
      }
      setServerError(formatLoginError(err));
    }
  };

  const onSubmitCredentials = (values: CredentialsValues) => {
    if (effectiveRecaptchaSiteKey && !recaptchaToken) {
      return;
    }
    void attemptCredentialsLogin(values);
  };

  const onSubmitMfa = () => {
    if (!mfaChallengeToken || otp.length !== OTP_LENGTH) {
      return;
    }
    void attemptMfaLogin(mfaChallengeToken, otp);
  };

  const backToCredentials = () => {
    setStep("credentials");
    setMfaChallengeToken(null);
    setOtp("");
    setServerError(null);
    setRecaptchaToken(null);
  };

  return (
    <div className="relative min-h-dvh text-slate-200">
      <VaultBackdrop />

      <div className="relative z-10 grid min-h-dvh lg:grid-cols-[1.15fr_1fr]">
        {/* Left: branding & marketing panel over the decorative SVG background (desktop only) */}
        <div className="hidden flex-col justify-between gap-8 px-10 py-8 xl:px-14 xl:py-10 lg:flex">
          <div className="flex flex-col items-start gap-3">
            <BrandLogo size="lg" />
            <p className="inline-flex items-center gap-2 rounded-full border border-forge-purple/35 bg-forge-purple/10 px-3 py-1 text-xs font-medium tracking-wide text-vault-accent-bright">
              <span className="h-1.5 w-1.5 rounded-full bg-forge-cyan" />
              Security Plane do ecossistema Darckware
            </p>
          </div>

          <motion.div
            initial={{ opacity: 0, y: 20 }}
            animate={{ opacity: 1, y: 0 }}
            transition={{ duration: 0.6, ease: "easeOut" }}
            className="max-w-xl"
          >
            <h1 className="font-heading text-3xl font-semibold leading-tight tracking-tight text-slate-100 xl:text-4xl">
              O cofre central de credenciais para humanos, agentes e serviços.
            </h1>

            <div className="mt-5 flex flex-col gap-3.5 xl:mt-6 xl:gap-4">
              {PILLARS.map((p, i) => (
                <motion.div
                  key={p.title}
                  initial={{ opacity: 0, x: -16 }}
                  animate={{ opacity: 1, x: 0 }}
                  transition={{ duration: 0.5, delay: 0.2 + i * 0.12 }}
                  className="flex items-start gap-4"
                >
                  <div className="rounded-lg border border-vault-surface-border bg-vault-surface-dim/90 p-2.5 backdrop-blur-sm">
                    <p.icon className="h-5 w-5 text-vault-accent-bright" />
                  </div>
                  <div>
                    <p className="font-heading font-medium text-slate-100">{p.title}</p>
                    <p className="text-sm text-slate-300/90">{p.text}</p>
                  </div>
                </motion.div>
              ))}
            </div>

            <SecurityPipelineShowcase />
          </motion.div>

          <p className="pt-2 font-mono text-xs text-slate-500">
            ForgeVault · API v1 · organization → project → environment → secret
          </p>
        </div>

        {/* Right: sign-in panel */}
        <div className="flex items-center justify-center p-6 lg:border-l lg:border-vault-surface-border/70 lg:bg-vault-bg/60 lg:backdrop-blur-md">
          <motion.div
            initial={{ opacity: 0, y: 16 }}
            animate={{ opacity: 1, y: 0 }}
            transition={{ duration: 0.4, ease: "easeOut" }}
            className="w-full max-w-sm"
          >
            <div className="mb-8 flex flex-col items-center lg:hidden">
              <BrandLogo size="lg" />
            </div>

            <div className="rounded-xl border border-vault-surface-border bg-vault-surface-dim p-6 shadow-2xl shadow-black/30 sm:p-8">
              {step === "credentials" ? (
                <>
                  <div className="mb-6">
                    <h2 className="text-2xl font-semibold tracking-tight text-slate-100">Bem-vindo de volta</h2>
                    <p className="mt-1 text-sm text-slate-400">Entre para acessar seu cofre</p>
                  </div>

                  {ssoEnabled && (
                    <div className="mb-4 flex flex-col gap-3">
                      <Button
                        type="button"
                        isLoading={ssoPending}
                        onClick={() => void handleForgeAuthLogin()}
                        className="w-full justify-center gap-2"
                      >
                        <ShieldCheck className="h-4 w-4" />
                        Entrar com ForgeAuth
                      </Button>

                      {!showLocalForm && serverError && (
                        <div
                          role="alert"
                          className="flex items-start gap-2.5 rounded-lg border border-vault-danger/35 bg-vault-danger/10 px-3.5 py-2.5 text-xs leading-relaxed text-vault-danger"
                        >
                          <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
                          <span>{serverError}</span>
                        </div>
                      )}

                      <button
                        type="button"
                        onClick={() => setShowLocalForm((v) => !v)}
                        className="inline-flex items-center justify-center gap-1.5 pt-1 text-xs text-slate-400 hover:text-slate-200 transition-colors"
                      >
                        {showLocalForm ? (
                          <>
                            <ChevronUp className="h-3.5 w-3.5" />
                            Ocultar acesso local
                          </>
                        ) : (
                          <>
                            <ChevronDown className="h-3.5 w-3.5" />
                            Acesso local de emergência (R12)
                          </>
                        )}
                      </button>
                    </div>
                  )}

                  {showLocalForm && (
                  <form onSubmit={handleSubmit(onSubmitCredentials)} className="flex flex-col gap-4">
                    <Input
                      label="Email ou usuário"
                      type="text"
                      autoComplete="username"
                      leadingIcon={<Users className="h-4 w-4" />}
                      {...register("email")}
                      error={errors.email?.message}
                    />

                    <Input
                      label="Senha"
                      type={showPassword ? "text" : "password"}
                      leadingIcon={<KeyRound className="h-4 w-4" />}
                      trailingElement={
                        <button
                          type="button"
                          onClick={() => setShowPassword((s) => !s)}
                          className="text-slate-500 hover:text-slate-200"
                          tabIndex={-1}
                          aria-label={showPassword ? "Ocultar senha" : "Mostrar senha"}
                        >
                          {showPassword ? <EyeOff className="h-4 w-4" /> : <Eye className="h-4 w-4" />}
                        </button>
                      }
                      {...register("password")}
                      error={errors.password?.message}
                    />

                    <label className="flex items-center gap-2 text-sm text-slate-400 select-none">
                      <input
                        type="checkbox"
                        checked={rememberMe}
                        onChange={(e) => setRememberMeChecked(e.target.checked)}
                        className="h-3.5 w-3.5 rounded border-vault-surface-border bg-white/5 accent-vault-accent"
                      />
                      Manter conectado
                    </label>

                    {effectiveRecaptchaSiteKey && (
                      <div className="flex justify-center">
                        <div className="h-[74px] w-[300px] overflow-hidden rounded-lg border border-vault-surface-border [color-scheme:light]">
                          <div className="-ml-[1px] -mt-[1px]">
                            <ReCAPTCHA
                              key={`${resolvedTheme}-${effectiveRecaptchaSiteKey}`}
                              ref={recaptchaRef}
                              sitekey={effectiveRecaptchaSiteKey}
                              theme={resolvedTheme}
                              onChange={(token) => setRecaptchaToken(token)}
                              onExpired={() => setRecaptchaToken(null)}
                            />
                          </div>
                        </div>
                      </div>
                    )}

                    {serverError && (
                      <div
                        role="alert"
                        className="flex items-start gap-2.5 rounded-lg border border-vault-danger/35 bg-vault-danger/10 px-3.5 py-2.5 text-xs leading-relaxed text-vault-danger"
                      >
                        <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
                        <span>{serverError}</span>
                      </div>
                    )}

                    <Button
                      type="submit"
                      isLoading={login.isPending}
                      disabled={Boolean(effectiveRecaptchaSiteKey) && !recaptchaToken}
                      className="mt-2 gap-2"
                    >
                      <ShieldCheck className="h-4 w-4" />
                      Entrar
                    </Button>
                  </form>
                  )}
                </>
              ) : (
                <>
                  <button
                    type="button"
                    onClick={backToCredentials}
                    className="mb-4 flex items-center gap-1.5 text-xs text-slate-500 hover:text-slate-200"
                  >
                    <ArrowLeft className="h-3.5 w-3.5" />
                    Voltar
                  </button>

                  <div className="mb-6">
                    <h2 className="text-2xl font-semibold tracking-tight text-slate-100">Verificação em duas etapas</h2>
                    <p className="mt-1 text-sm text-slate-400">
                      Digite o código de 6 dígitos do seu aplicativo autenticador (Google Authenticator, 1Password, etc.)
                    </p>
                  </div>

                  <form
                    onSubmit={(e) => {
                      e.preventDefault();
                      onSubmitMfa();
                    }}
                    className="flex flex-col gap-4"
                  >
                    <OtpInput value={otp} onChange={setOtp} autoFocus />

                    {serverError && (
                      <div
                        role="alert"
                        className="flex items-start gap-2.5 rounded-lg border border-vault-danger/35 bg-vault-danger/10 px-3.5 py-2.5 text-xs leading-relaxed text-vault-danger"
                      >
                        <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
                        <span>{serverError}</span>
                      </div>
                    )}

                    <Button
                      type="submit"
                      isLoading={login.isPending}
                      disabled={otp.length !== OTP_LENGTH}
                      className="mt-2 gap-2"
                    >
                      <ShieldCheck className="h-4 w-4" />
                      Verificar
                    </Button>
                  </form>
                </>
              )}
            </div>

            <p className="mt-6 text-center text-xs text-slate-500">
              Acesso restrito — toda atividade neste sistema é auditada.
            </p>
          </motion.div>
        </div>
      </div>
    </div>
  );
}
