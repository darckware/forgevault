# Conector MCP do ForgeVault para Meta Muse

> **Status:** Ativo (`docs/operations/MUSE_MCP_CONNECTOR.md`) — versão 1.0.0, 13/12/2026.  
> **Versão do documento:** 1.0.0 — 13/12/2026  
> **Escopo:** Integração do agente pessoal **Meta Muse** ao **ForgeVault** via servidor MCP Streamable HTTP (`/mcp`) autenticado por Bearer Token (`ServiceAccount`).  
> **Aprovado por:** Marcelo Darck (Darckware)

---

## Controle de versões

| Versão | Data | Autor | Descrição |
| --- | --- | --- | --- |
| 1.0.0 | 13/12/2026 | Dartan | Documentação inicial do conector MCP do ForgeVault para Meta Muse: arquitetura, provisionamento, catálogo de tools, segurança e troubleshooting. |

---

## 1. Visão geral e arquitetura

O **ForgeVault** expõe um servidor nativo **Model Context Protocol (MCP)** sobre **Streamable HTTP** em `https://forgevault.darckware.net/mcp`, permitindo que o **Meta Muse** descubra organizações/projetos/ambientes autorizados, crie estrutura, armazene novas credenciais (criptografadas com AES-256-GCM) e revele valores sob demanda com trilha completa de auditoria.

```mermaid
flowchart LR
    Muse["Meta Muse (Secure VM / Custom Connector)"] -->|"HTTPS POST /mcp<br/>Authorization: Bearer fv_sa_..."| Nginx["forgevault-web (Nginx)<br/>location = /mcp & ^~ /mcp/"]
    Nginx -->|"HTTP/1.1 · proxy_buffering off<br/>read_timeout 300s"| Api["forgevault-api (.NET 10)<br/>app.MapMcp('/mcp').RequireAuthorization()"]
    Api -->|"RBAC + SecretAccessAuthorizer<br/>AES-256-GCM + AuditLog"| Pg["PostgreSQL (forgevault)"]
```

### Detalhes de roteamento no Nginx (`src/ForgeVault.Web/nginx.conf`)
- As rotas `location = /mcp` e `location ^~ /mcp/` fazem proxy exclusivo para `http://api:8080/mcp` (sem sombrear as rotas da SPA `/mcp-servers` e `/mcp-assignments`).
- `proxy_buffering off`, `proxy_cache off` e `proxy_read_timeout 300s` garantem compatibilidade total com transporte Streamable HTTP / SSE.
- Headers de segurança aplicados: `Cache-Control: no-store, no-cache`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`.

---

## 2. Identidade utilizada (Service Account vs. Conta de Login)

O ForgeVault separa claramente dois tipos de identidade para agentes:

| Tipo | Tabela | Autenticação | Uso recomendado |
| --- | --- | --- | --- |
| **Agente de Serviço (`ServiceAccount`)** | `service_accounts` | Bearer Token (`fv_sa_...`) | **Conector MCP do Meta Muse**, integrações automáticas e servidores MCP. Escopo definido explicitamente em **Access & Roles** ou **SecretAccessGrant**. |
| **Agente de Conta (`User` com perfil `Agent`)** | `users` | Login (`username` + senha → JWT) | Acesso interativo ao painel web (ex.: `lia-agente`), isolado automaticamente às organizações e credenciais criadas pela própria conta. |

Para o conector MCP do Meta Muse utiliza-se uma **Service Account** dedicada (`muse`), com permissão restrita à Organization **`Muse`**.

---

## 3. Provisionamento e conexão passo a passo

### 3.1. No ForgeVault
1. Acesse **Service Accounts** → **New Service Account** e crie a conta `muse` (se ainda não existir).
2. Clique em **Issue Token** e copie o token `fv_sa_...` (exibido uma única vez; no banco fica apenas o hash SHA-256).
3. Acesse **Access & Roles** e atribua uma role à Service Account `muse` no escopo **Organization → `Muse`**:
   - **`ProjectAdmin`** *(recomendado para autonomia total dentro da org `Muse`)*: permite criar/editar/excluir Projects, Environments e Secrets dentro de `Muse`, sem nenhum acesso administrativo global (`UserManage`, `RoleAssignmentWrite`, `AuditRead` e `McpRegistryWrite` permanecem bloqueados).
   - **`Agent`** *(mais restritivo)*: permite apenas ler, revelar, criar, atualizar, rotacionar e revogar Secrets em ambientes já criados dentro de `Muse`.
   - **`SecretAccessGrant`** *(granular por credencial)*: caso queira liberar apenas credenciais específicas sem dar acesso à organização inteira.

### 3.2. No Meta Muse
1. Abra **Settings → Connectors** (ou solicite diretamente no chat do Meta Muse):
   > *"Create a custom connector named ForgeVault for a remote streamable HTTP MCP server at `https://forgevault.darckware.net/mcp` using Bearer token authentication."*
2. Preencha os parâmetros quando solicitado:
   - **Endpoint URL:** `https://forgevault.darckware.net/mcp`
   - **Transport:** Streamable HTTP (MCP)
   - **Authentication:** Bearer Token / API Key → informe o token `fv_sa_...` no prompt seguro de credenciais do Muse (nunca cole o token em texto aberto no chat).

---

## 4. Catálogo de tools MCP disponíveis para o conector

Todas as tools abaixo aplicam exatamente o mesmo motor RBAC (`IPermissionChecker`), `SecretAccessAuthorizer` e trilha de auditoria (`audit_logs`) da API REST.

### 4.1. Descoberta de estrutura (somente leitura, escopada)
| Tool | Parâmetros | Comportamento |
| --- | --- | --- |
| `organization.list` | *(nenhum)* | Lista apenas as Organizations onde a identidade possui `RoleAssignment` ativo ou `SecretAccessGrant` (para `muse`, retorna somente `Muse`). |
| `project.list` | `organizationId` | Lista projetos da Organization autorizada; retorna `forbidden` fora do escopo. |
| `environment.list` | `projectId` | Lista ambientes do Project autorizado; retorna `forbidden` fora do escopo. |
| `secret.list` | `environmentId?` | Lista metadados das credenciais acessíveis (nunca retorna valores em texto puro). |

### 4.2. Consulta e revelação de credenciais
| Tool | Parâmetros | Comportamento |
| --- | --- | --- |
| `secret.metadata` | `secretId` | Retorna metadados de uma credencial específica (exige permissão de leitura/escrita ou grant; auditado como `SECRET_READ`). |
| `credential.request` | `secretId`, `accessMode?`, `taskId?`, `onBehalfOfAgent?`, `runtimeSessionRef?` | Descriptografa e devolve o valor atual (`accessMode=REVEAL`). Registra `SECRET_REVEAL` ou `FAILED_ACCESS` na auditoria. |
| `capability.check` | `secretId`, `permission` | Simula se a identidade tem permissão (`SecretReadValue`, `SecretWrite`, etc.) sem revelar o valor. |

### 4.3. Provisionamento e ciclo de vida (requer `ProjectAdmin` / `SecretWrite`)
| Tool | Parâmetros principais | Comportamento |
| --- | --- | --- |
| `admin.project.create` | `organizationId`, `name`, `slug`, `description?` | Cria um Project dentro da Organization autorizada (`ProjectWrite`). |
| `admin.environment.create` | `projectId`, `name` (`Development`/`Staging`/`Production`/`Shared`), `slug` | Cria um Environment dentro do Project (`EnvironmentWrite`). |
| `admin.secret.create` | `environmentId`, `name`, `type`, `value`, `provider?`, `description?`, `expiresAt?` | Cria a credencial e sua versão 1 criptografada com AES-256-GCM. |
| `admin.secret.update` | `secretId`, `value`, `description?`, `expiresAt?` | Grava nova versão imutável (`SECRET_UPDATE`). |
| `admin.secret.rotate` | `secretId`, `value` | Rotaciona a credencial criando nova versão (`SECRET_ROTATE`). |
| `admin.secret.revoke` | `secretId` | Revoga a credencial e revoga em cascata grants e assignments vinculados (`SECRET_REVOKE`). |
| `admin.secret.set_restriction` | `secretId`, `restricted` | Marca/desmarca modo restrito (exige `SecretAccessGrant` explícito até para admins). |
| `admin.secret.impact` | `secretId` | Lista consumidores afetados antes de rotacionar ou revogar. |
| `admin.secret.grant_access` / `admin.secret.revoke_access` | `secretId` + `identityId` / `secretAccessGrantId` | Gerencia grants individuais de leitura por credencial. |

*(Tools de governança global como `admin.audit.search`, `admin.role.grant`, `admin.agent.register` e `admin.mcp.*` exigem `Owner`/`Admin` e retornam `forbidden` para a Service Account `muse`.)*

---

## 5. Segurança, isolamento e rotação de token

- **Isolamento multi-organização:** com a role `ProjectAdmin` restrita à Organization `Muse`, a Service Account `muse` não consegue listar nem consultar `darckware`, `semed` ou qualquer credencial fora de `Muse`.
- **Auditoria obrigatória:** toda leitura (`SECRET_READ`), revelação (`SECRET_REVEAL`), tentativa negada (`FAILED_ACCESS`), criação, rotação e revogação é gravada em `audit_logs` com `actor_type = ServiceAccount` e `actor_id = <muse_service_account_id>`. Valores em texto puro nunca são gravados em logs.
- **Rotação e revogação emergencial:**
  - Para rotacionar: em **Service Accounts → `muse`**, emita um novo token, atualize no Meta Muse e revogue o token antigo.
  - Para revogar imediatamente: revogue o token ativo ou desative a Service Account `muse` em **Service Accounts** — o bloqueio tem efeito na requisição seguinte.

---

## 6. Validação e troubleshooting

### Teste rápido de conectividade (handshake MCP)
```bash
curl -s -X POST https://forgevault.darckware.net/mcp \
  -H "Authorization: Bearer <TOKEN_FV_SA>" \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"verify","version":"1.0"}}}'
```
Resposta esperada: `event: message` contendo `"serverInfo":{"name":"ForgeVault.Api","version":"1.0.0.0"}`.

### Erros comuns
| Sintoma / Código | Causa provável | Ação |
| --- | --- | --- |
| `HTTP 401 Unauthorized` | Token ausente, inválido, revogado ou Service Account desativada. | Conferir header `Authorization: Bearer fv_sa_...` e status em **Service Accounts**. |
| `forbidden` em `project.list` / `secret.create` | Service Account sem `RoleAssignment` na Organization ou sem permissão (`ProjectAdmin` vs `Agent`). | Verificar escopo e role em **Access & Roles**. |
| `secret_not_active` em `credential.request` | Credencial revogada ou expirada (`expiresAt <= now`). | Verificar status na tela do Secret ou rotacionar/criar nova credencial. |
| `organization.list` retorna `[]` | Service Account criada sem nenhuma role atribuída e sem `SecretAccessGrant`. | Atribuir role em **Access & Roles** (ex.: `ProjectAdmin` em `Muse`). |
