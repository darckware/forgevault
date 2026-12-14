import { useState } from "react";
import { Link } from "react-router-dom";
import {
  BookOpen,
  Check,
  Copy,
  ExternalLink,
  KeyRound,
  Lock,
  Plug,
  ShieldCheck,
  Terminal,
} from "lucide-react";
import { Button } from "@/components/ui/Button";

type ClientTab = "muse" | "claude" | "yaml" | "curl";

function CodeBlock({ code, label }: { code: string; label?: string }) {
  const [copied, setCopied] = useState(false);

  async function handleCopy() {
    try {
      await navigator.clipboard.writeText(code);
      setCopied(true);
      setTimeout(() => setCopied(false), 1800);
    } catch {
      // Ignore clipboard failures
    }
  }

  return (
    <div className="rounded-xl border border-vault-surface-border bg-vault-bg-deep overflow-hidden">
      <div className="flex items-center justify-between border-b border-vault-surface-border/70 px-3.5 py-2 text-xs text-slate-400">
        <span className="font-mono">{label ?? "config"}</span>
        <button
          type="button"
          onClick={handleCopy}
          className="inline-flex items-center gap-1.5 rounded-md px-2 py-1 text-xs font-medium text-slate-300 transition-colors hover:bg-vault-surface-dim hover:text-white"
        >
          {copied ? (
            <>
              <Check className="h-3.5 w-3.5 text-emerald-400" />
              Copiado
            </>
          ) : (
            <>
              <Copy className="h-3.5 w-3.5" />
              Copiar
            </>
          )}
        </button>
      </div>
      <pre className="overflow-x-auto p-4 text-xs leading-relaxed text-slate-200 font-mono">
        <code>{code}</code>
      </pre>
    </div>
  );
}

const TOOL_GROUPS = [
  {
    title: "Descoberta (Escopo RBAC)",
    badge: "Leitura segura",
    tools: [
      { name: "organization.list", desc: "Lista organizações acessíveis ao token." },
      { name: "project.list", desc: "Lista projetos dentro de uma organização permitida." },
      { name: "environment.list", desc: "Lista ambientes (ex.: Shared, Production) de um projeto." },
      { name: "secret.list", desc: "Lista metadados dos segredos (nunca retorna o valor)." },
      { name: "secret.metadata", desc: "Detalhes de versão/status de um segredo pelo UUID." },
    ],
  },
  {
    title: "Captura Protegida (Zero-Trust)",
    badge: "Uso único",
    tools: [
      {
        name: "secret.capture_link.create",
        desc: "Gera URL HTTPS temporária (5 min, uso único) com campo password mascarado para enviar a credencial direto ao cofre.",
      },
      {
        name: "secret.capture_link.status",
        desc: "Consulta se o link já foi submetido e retorna apenas o secretId (UUID), sem expor token ou valor.",
      },
    ],
  },
  {
    title: "Acesso & Gestão (RBAC estrito)",
    badge: "Auditado",
    tools: [
      { name: "credential.request", desc: "Revela o valor de um segredo (exige SecretReadValue e registra SECRET_REVEAL na auditoria)." },
      { name: "admin.secret.create", desc: "Cria segredo diretamente via API/MCP (exige SecretWrite)." },
      { name: "admin.secret.rotate", desc: "Rotaciona um segredo criando nova versão imutável." },
    ],
  },
];

export function McpConfigPage() {
  const [activeTab, setActiveTab] = useState<ClientTab>("muse");
  const [copiedUrl, setCopiedUrl] = useState(false);

  const origin =
    typeof window !== "undefined" && window.location.origin.startsWith("http")
      ? window.location.origin
      : "https://forgevault.darckware.net";
  const mcpEndpoint = `${origin}/mcp`;

  async function handleCopyEndpoint() {
    try {
      await navigator.clipboard.writeText(mcpEndpoint);
      setCopiedUrl(true);
      setTimeout(() => setCopiedUrl(false), 1800);
    } catch {
      // Ignore
    }
  }

  const museSnippet = `Conector MCP Remoto (Streamable HTTP)
-------------------------------------
URL do Servidor : ${mcpEndpoint}
Autenticação    : Bearer Token
Header          : Authorization: Bearer fv_sa_<SEU_TOKEN_AQUI>

Ferramentas recomendadas para agentes externos:
- organization.list
- project.list
- environment.list
- secret.list
- secret.metadata
- secret.capture_link.create
- secret.capture_link.status`;

  const claudeSnippet = `{
  "mcpServers": {
    "forgevault": {
      "type": "streamable-http",
      "url": "${mcpEndpoint}",
      "headers": {
        "Authorization": "Bearer fv_sa_<SEU_TOKEN_AQUI>"
      }
    }
  }
}`;

  const yamlSnippet = `mcp_servers:
  forgevault:
    transport: streamable-http
    url: "${mcpEndpoint}"
    headers:
      Authorization: "Bearer fv_sa_<SEU_TOKEN_AQUI>"`;

  const curlSnippet = `curl -sS -X POST "${mcpEndpoint}" \\
  -H "Authorization: Bearer fv_sa_<SEU_TOKEN_AQUI>" \\
  -H "Content-Type: application/json" \\
  -H "Accept: application/json, text/event-stream" \\
  -d '{
    "jsonrpc": "2.0",
    "id": 1,
    "method": "initialize",
    "params": {
      "protocolVersion": "2025-03-26",
      "capabilities": {},
      "clientInfo": { "name": "test-client", "version": "1.0" }
    }
  }'`;

  return (
    <div className="mx-auto max-w-5xl space-y-6">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="flex items-center gap-2.5 text-xl font-semibold text-white sm:text-2xl">
            <BookOpen className="h-6 w-6 text-sky-400" />
            MCP Config
          </h1>
          <p className="mt-1 text-sm text-slate-400">
            Guia completo para conectar aplicações externas e agentes ao servidor MCP do ForgeVault.
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Link to="/service-accounts">
            <Button variant="secondary" size="sm">
              <KeyRound className="h-4 w-4 mr-1.5" />
              Service Accounts
            </Button>
          </Link>
          <Link to="/access">
            <Button variant="secondary" size="sm">
              <ShieldCheck className="h-4 w-4 mr-1.5" />
              Access &amp; Roles
            </Button>
          </Link>
        </div>
      </div>

      {/* Endpoint card */}
      <section className="rounded-xl border border-vault-surface-border bg-vault-surface p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Plug className="h-4 w-4 text-sky-400" />
            <h2 className="text-sm font-semibold text-white">Endpoint MCP (Streamable HTTP)</h2>
          </div>
          <span className="inline-flex items-center gap-1.5 rounded-full border border-emerald-500/30 bg-emerald-500/10 px-2.5 py-0.5 text-xs font-medium text-emerald-300">
            <Lock className="h-3 w-3" />
            Bearer fv_sa_... obrigatório
          </span>
        </div>

        <div className="flex flex-col gap-2 sm:flex-row sm:items-center">
          <code className="flex-1 rounded-lg border border-vault-surface-border bg-vault-bg-deep px-3.5 py-2.5 text-sm font-mono text-sky-300 break-all">
            {mcpEndpoint}
          </code>
          <Button type="button" variant="secondary" size="sm" onClick={handleCopyEndpoint}>
            {copiedUrl ? (
              <>
                <Check className="h-4 w-4 mr-1.5 text-emerald-400" />
                Copiado
              </>
            ) : (
              <>
                <Copy className="h-4 w-4 mr-1.5" />
                Copiar URL
              </>
            )}
          </Button>
        </div>

        <ol className="grid gap-3 pt-1 sm:grid-cols-3 text-xs text-slate-300">
          <li className="rounded-lg border border-vault-surface-border/70 bg-vault-bg-deep/60 p-3">
            <span className="font-semibold text-sky-300 block mb-1">1. Crie uma Service Account</span>
            Em <strong>Service Accounts</strong>, crie uma conta dedicada para a aplicação externa e emita um token{" "}
            <code className="text-slate-100">fv_sa_...</code>.
          </li>
          <li className="rounded-lg border border-vault-surface-border/70 bg-vault-bg-deep/60 p-3">
            <span className="font-semibold text-sky-300 block mb-1">2. Defina o escopo mínimo</span>
            Em <strong>Access &amp; Roles</strong>, vincule a Service Account apenas à Organização/Projeto necessário
            (ex.: <code className="text-slate-100">ServiceAccount</code> ou <code className="text-slate-100">ProjectAdmin</code>).
          </li>
          <li className="rounded-lg border border-vault-surface-border/70 bg-vault-bg-deep/60 p-3">
            <span className="font-semibold text-sky-300 block mb-1">3. Configure no cliente MCP</span>
            Informe a URL acima com header <code className="text-slate-100">Authorization: Bearer fv_sa_...</code> e
            ative somente as tools que o agente precisa.
          </li>
        </ol>
      </section>

      {/* Client examples */}
      <section className="rounded-xl border border-vault-surface-border bg-vault-surface p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="flex items-center gap-2 text-sm font-semibold text-white">
            <Terminal className="h-4 w-4 text-sky-400" />
            Exemplos por Aplicação Externa
          </h2>
          <div className="flex flex-wrap gap-1.5">
            {(
              [
                { id: "muse", label: "Meta Muse" },
                { id: "claude", label: "Claude / Cursor (JSON)" },
                { id: "yaml", label: "Hermes / Antigravity (YAML)" },
                { id: "curl", label: "Teste cURL" },
              ] as const
            ).map((tab) => (
              <button
                key={tab.id}
                type="button"
                onClick={() => setActiveTab(tab.id)}
                className={`rounded-lg px-3 py-1.5 text-xs font-medium transition-colors ${
                  activeTab === tab.id
                    ? "bg-sky-500/20 text-sky-200 border border-sky-500/40"
                    : "bg-vault-bg-deep text-slate-400 border border-vault-surface-border hover:text-slate-200"
                }`}
              >
                {tab.label}
              </button>
            ))}
          </div>
        </div>

        {activeTab === "muse" && <CodeBlock label="Meta Muse — Custom MCP Connector" code={museSnippet} />}
        {activeTab === "claude" && <CodeBlock label="claude_desktop_config.json / .mcp.json" code={claudeSnippet} />}
        {activeTab === "yaml" && <CodeBlock label="mcp_servers.yaml" code={yamlSnippet} />}
        {activeTab === "curl" && <CodeBlock label="bash — smoke test initialize" code={curlSnippet} />}
      </section>

      {/* Tools catalog */}
      <section className="space-y-3">
        <h2 className="text-sm font-semibold text-white">Principais Tools MCP Disponíveis</h2>
        <div className="grid gap-4 md:grid-cols-3">
          {TOOL_GROUPS.map((group) => (
            <div
              key={group.title}
              className="rounded-xl border border-vault-surface-border bg-vault-surface p-4 space-y-3"
            >
              <div className="flex items-center justify-between gap-2">
                <h3 className="text-xs font-semibold uppercase tracking-wide text-slate-200">{group.title}</h3>
                <span className="rounded-full bg-sky-500/15 px-2 py-0.5 text-[11px] font-medium text-sky-300">
                  {group.badge}
                </span>
              </div>
              <ul className="space-y-2.5 text-xs">
                {group.tools.map((tool) => (
                  <li key={tool.name} className="space-y-0.5">
                    <code className="font-mono text-sky-300">{tool.name}</code>
                    <p className="text-slate-400 leading-relaxed">{tool.desc}</p>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      </section>

      {/* Security notes */}
      <section className="rounded-xl border border-amber-500/30 bg-amber-500/5 p-4 space-y-2 text-xs text-slate-300">
        <p className="font-semibold text-amber-200 flex items-center gap-1.5">
          <ShieldCheck className="h-4 w-4 text-amber-400" />
          Boas práticas de segurança para integrações externas
        </p>
        <ul className="list-disc pl-5 space-y-1 text-slate-300/90">
          <li>
            Use sempre uma <strong>Service Account exclusiva por agente/aplicação</strong> e restrita à sua organização
            (nunca reutilize tokens <code>Owner</code> ou <code>Admin</code> globais).
          </li>
          <li>
            Para capturar chaves criadas em consoles externos sem expor o valor na conversa, use{" "}
            <code className="text-sky-300">secret.capture_link.create</code> (gera URL <code>/capture/&lt;token&gt;</code>{" "}
            de uso único com campo mascarado).
          </li>
          <li>
            Todas as chamadas MCP são registradas na aba{" "}
            <Link to="/audit" className="text-sky-300 underline underline-offset-2 inline-flex items-center gap-0.5">
              Audit <ExternalLink className="h-3 w-3" />
            </Link>{" "}
            sem gravar valores em texto claro.
          </li>
        </ul>
      </section>
    </div>
  );
}
