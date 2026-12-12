import { useRef, useState } from "react";
import type { ClipboardEvent, KeyboardEvent } from "react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useLocation, useNavigate } from "react-router-dom";
import { motion } from "framer-motion";
import ReCAPTCHA from "react-google-recaptcha";
import { ArrowLeft, Eye, EyeOff, KeyRound, Lock, ScrollText, ShieldCheck, Users } from "lucide-react";
import { Input } from "@/components/ui/Input";
import { Button } from "@/components/ui/Button";
import { ApiError } from "@/lib/api";
import { useLogin } from "@/hooks/useAuth";
import { getRememberMe, setRememberMe } from "@/stores/authStore";

const credentialsSchema = z.object({
  // No .email() format check — the backend accepts a User's Username (M15) here too
  // (AuthService.LoginAsync), so any non-empty identifier is valid at this layer.
  email: z.string().min(1, "Required"),
  password: z.string().min(1, "Required"),
});
type CredentialsValues = z.infer<typeof credentialsSchema>;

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

/** Official ForgeVault v1.1 login backdrop (ForgeVault_Kit_Marketing_v1.1):
 * decorative vector shield/lock artwork subtly layered in the background on desktop (lg:),
 * solid canvas on mobile so the form and marketing copy remain 100% legible. */
function VaultBackdrop() {
  return (
    <div className="pointer-events-none absolute inset-0 overflow-hidden bg-vault-bg" aria-hidden="true">
      <div className="hidden h-full w-full bg-[url('/login-bg-light.svg')] bg-cover bg-center bg-no-repeat opacity-35 dark:bg-[url('/login-bg-dark.svg')] dark:opacity-45 lg:block" />
      <div className="hidden h-full w-full bg-gradient-to-r from-vault-bg/85 via-vault-bg/45 to-vault-bg/80 lg:block" />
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
          setServerError(code ?? "Login failed");
        }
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
      if (err instanceof ApiError) {
        const code = err.body?.error;
        if (code === "invalid_mfa_challenge") {
          setStep("credentials");
          setMfaChallengeToken(null);
          setOtp("");
          setServerError("Sessão de verificação expirada. Entre novamente.");
        } else {
          setServerError(code ?? "Login failed");
        }
      }
    }
  };

  const onSubmitCredentials = (values: CredentialsValues) => {
    if (RECAPTCHA_SITE_KEY && !recaptchaToken) {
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
        <div className="hidden flex-col justify-between p-12 lg:flex">
          <div>
            <img src="/forgevault-logo-light.svg?v=1.1" alt="ForgeVault" className="h-12 w-auto dark:hidden" />
            <img src="/forgevault-logo-dark.svg?v=1.1" alt="ForgeVault" className="hidden h-12 w-auto dark:block" />
          </div>

          <motion.div
            initial={{ opacity: 0, y: 20 }}
            animate={{ opacity: 1, y: 0 }}
            transition={{ duration: 0.6, ease: "easeOut" }}
            className="max-w-lg"
          >
            <p className="mb-4 inline-flex items-center gap-2 rounded-full border border-forge-purple/35 bg-forge-purple/10 px-3 py-1 text-xs font-medium tracking-wide text-vault-accent-bright">
              <span className="h-1.5 w-1.5 rounded-full bg-forge-cyan" />
              Security Plane do ecossistema Darckware
            </p>
            <h1 className="font-heading text-4xl font-semibold leading-tight tracking-tight text-slate-100">
              O cofre central de credenciais para humanos, agentes e serviços.
            </h1>

            <div className="mt-10 flex flex-col gap-6">
              {PILLARS.map((p, i) => (
                <motion.div
                  key={p.title}
                  initial={{ opacity: 0, x: -16 }}
                  animate={{ opacity: 1, x: 0 }}
                  transition={{ duration: 0.5, delay: 0.2 + i * 0.12 }}
                  className="flex items-start gap-4"
                >
                  <div className="rounded-lg border border-vault-surface-border bg-vault-surface-dim/80 p-2.5 backdrop-blur-sm">
                    <p.icon className="h-5 w-5 text-vault-accent-bright" />
                  </div>
                  <div>
                    <p className="font-heading font-medium text-slate-100">{p.title}</p>
                    <p className="text-sm text-slate-400">{p.text}</p>
                  </div>
                </motion.div>
              ))}
            </div>
          </motion.div>

          <p className="font-mono text-xs text-slate-500">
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
              <img src="/forgevault-logo-light.svg?v=1.1" alt="ForgeVault" className="h-14 w-auto dark:hidden" />
              <img src="/forgevault-logo-dark.svg?v=1.1" alt="ForgeVault" className="hidden h-14 w-auto dark:block" />
            </div>

            <div className="rounded-xl border border-vault-surface-border bg-vault-surface-dim p-6 shadow-2xl shadow-black/30 sm:p-8">
              {step === "credentials" ? (
                <>
                  <div className="mb-6">
                    <h2 className="text-2xl font-semibold tracking-tight text-slate-100">Bem-vindo de volta</h2>
                    <p className="mt-1 text-sm text-slate-400">Entre para acessar seu cofre</p>
                  </div>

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
                      label="Password"
                      type={showPassword ? "text" : "password"}
                      leadingIcon={<KeyRound className="h-4 w-4" />}
                      trailingElement={
                        <button
                          type="button"
                          onClick={() => setShowPassword((s) => !s)}
                          className="text-slate-500 hover:text-slate-200"
                          tabIndex={-1}
                          aria-label={showPassword ? "Hide password" : "Show password"}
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

                    {RECAPTCHA_SITE_KEY && (
                      <div className="flex justify-center">
                        <ReCAPTCHA
                          ref={recaptchaRef}
                          sitekey={RECAPTCHA_SITE_KEY}
                          theme="dark"
                          onChange={(token) => setRecaptchaToken(token)}
                          onExpired={() => setRecaptchaToken(null)}
                        />
                      </div>
                    )}

                    {serverError && <p className="text-xs text-vault-danger">{serverError}</p>}

                    <Button
                      type="submit"
                      isLoading={login.isPending}
                      disabled={Boolean(RECAPTCHA_SITE_KEY) && !recaptchaToken}
                      className="mt-2 gap-2"
                    >
                      <ShieldCheck className="h-4 w-4" />
                      Entrar
                    </Button>
                  </form>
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

                    {serverError && <p className="text-center text-xs text-vault-danger">{serverError}</p>}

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
