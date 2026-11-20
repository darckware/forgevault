# Segurança da Aplicação — ForgeVault

Este documento descreve a arquitetura de segurança, os controles implementados, o checklist operacional de deploy e o roadmap de hardening do **ForgeVault** (cofre central de credenciais para humanos, agentes e serviços).

---

## 1. Modelo de Segurança e Hierarquia

O ForgeVault organiza recursos na hierarquia:

```
Organization → Project → Environment → Secret → SecretVersion
```

- **Usuários humanos** autenticam-se via email/username + senha, reCAPTCHA v2 (no passo 1) e TOTP MFA (quando habilitado), recebendo um **JWT de curta duração** (15 min) e um **Refresh Token** rotacionado (7 dias).
- **Agentes e serviços (`ServiceAccount`)** autenticam-se via tokens opacos `fv_sa_*` de 256 bits (CSPRNG), armazenados apenas como hash SHA-256.
- **`User.IsAdmin`** é um selo visual/cosmético de perfil — **nunca** é usado como bypass de autorização RBAC.

---

## 2. Criptografia e Proteção de Credenciais

### 2.1 Envelope Encryption (Secrets e Segredos TOTP)
- **Algoritmo:** AES-256-GCM com nonce aleatório de 96 bits (CSPRNG) e tag de autenticação de 128 bits (`AesGcmCodec.cs`, `AesGcmEnvelopeEncryptionService.cs`).
- **DEK por versão:** cada versão de secret (`SecretVersion`) e cada segredo TOTP recebe sua própria Data Encryption Key (DEK) de 256 bits gerada por CSPRNG e zerada da memória em bloco `finally` (`CryptographicOperations.ZeroMemory`).
- **Master Key (KEK):** carregada de `/root/.forgevault/master.key` via `LocalFileKeyProvider`. A API falha no startup (*fail-fast*) se o arquivo não existir, não tiver exatamente 32 bytes ou não possuir permissão Unix estrita `0600`.

### 2.2 Senhas e Tokens
- **Senhas de usuários:** PBKDF2-HMAC-SHA256 com 600.000 iterações, salt aleatório de 16 bytes e comparação em tempo constante (`FixedTimeEquals`).
- **Refresh tokens e tokens de Service Account:** 256 bits aleatórios (CSPRNG); apenas o hash SHA-256 é persistido no PostgreSQL.
- **Chave de assinatura JWT (`Jwt__SigningKey`):**
  - Removida do `appsettings.json` base (mantida apenas em `appsettings.Development.json` para ambiente local/testes).
  - Em `Production`, `JwtOptions` usa `ValidateOnStart()` e o `docker-compose.yml` exige `JWT_SIGNING_KEY` via `.env` (`${JWT_SIGNING_KEY:?...}`), impedindo subida com chave padrão.

---

## 3. Autenticação, MFA e Sessões (Usuários Humanos)

### 3.1 Login em 2 Etapas com reCAPTCHA v2 e Challenge Token
- **Passo 1 (`POST /api/v1/auth/login` com credenciais):**
  - Valida reCAPTCHA v2 sempre que `Recaptcha__SecretKey` estiver configurado.
  - Valida credenciais sem diferenciar "usuário inexistente" de "senha incorreta" (`invalid_credentials`).
  - Se a conta tiver `MfaEnabled = true`, retorna `401` com `error: "mfa_required"` e um **`mfaChallengeToken`** assinado (HS256, audiência exclusiva `forgevault-api:mfa-challenge`, `purpose: "mfa_challenge"`, validade de 5 minutos).
- **Passo 2 (`POST /api/v1/auth/login` com `mfaChallengeToken` + `mfaCode`):**
  - Não exige reenvio da senha em texto plano (o frontend não retém a senha no estado React durante a tela de 2FA).
  - Impede bypass do reCAPTCHA via envio de `mfaCode` arbitrário sem um `mfaChallengeToken` válido.

### 3.2 Proteção do MFA
- **`POST /api/v1/auth/mfa/enroll`:** bloqueia com `409 Conflict` (`mfa_already_enabled`) caso o usuário já possua MFA ativo, impedindo sobrescrita silenciosa do segredo TOTP por uma sessão comprometida.
- **`POST /api/v1/auth/mfa/disable`** e **`POST /api/v1/auth/change-password`:** exigem confirmação da senha atual (`currentPassword`). A troca de senha revoga todos os refresh tokens ativos do usuário.

### 3.3 Rotação de Refresh Token e Logout
- **Rotação atômica (`POST /api/v1/auth/refresh`):** executa revogação condicional atômica (`WHERE id = @id AND revoked_at IS NULL`) para impedir *race conditions*. Em caso de reuso de token já rotacionado, toda a família (`FamilyId`) é revogada imediatamente.
- **Verificação de conta ativa:** toda requisição autenticada via JWT valida no banco se o usuário continua `IsActive = true`.
- **Logout (`POST /api/v1/auth/logout`):** revoga o refresh token no servidor; o frontend limpa o cache do React Query (`queryClient.clear()`) e remove a sessão tanto de `localStorage` quanto de `sessionStorage`.

### 3.4 Rate Limiting
- Middleware nativo `UseRateLimiter` aplicado em `/api/v1/auth/login`, `/refresh`, `/logout`, `/change-password`, `/mfa/enroll`, `/mfa/verify` e `/mfa/disable` (política `"auth"`, janela fixa por IP, retornando `429 Too Many Requests`).
- Ativo por padrão em `Production` (`RateLimiting:Enabled = true`, 15 req/min) e desativado em `appsettings.Development.json` para não afetar desenvolvimento/testes automatizados.
- `UseForwardedHeaders` configurado para respeitar `X-Forwarded-For` / `X-Forwarded-Proto` atrás do proxy Nginx.

---

## 4. Autorização (RBAC) e Higiene no Ciclo de Vida

- **Papéis:** `Owner`, `Admin`, `Developer`, `ReadOnly` e `Agent`, herdados de cima para baixo (`Organization → Project → Environment`).
- **Isolamento entre organizações:** `Owner`/`Admin` de uma organização não pode alterar ou excluir outra organização (`OrganizationScopeTests`).
- **Criação de organização (`POST /api/v1/organizations`):** concede `Role.Owner` automaticamente ao criador **apenas** quando ele já possui `Owner`/`Admin` em escopo `Organization`, impedindo escalação de privilégio por identidades sem permissão ou restritas a projeto/ambiente.
- **Revogação em cascata ao excluir recursos:**
  - `DELETE /api/v1/organizations/{id}` revoga `RoleAssignment`s ativos da organização (`ACCESS_REVOKED`).
  - `DELETE /api/v1/projects/{id}` revoga `RoleAssignment`s ativos do projeto (`ACCESS_REVOKED`) e registra `PROJECT_DELETE`.
  - `DELETE /api/v1/environments/{id}` revoga `RoleAssignment`s ativos do ambiente (`ACCESS_REVOKED`) e registra `ENVIRONMENT_DELETE`.
  - `DELETE /api/v1/users/{id}` revoga `RoleAssignment`s, `SecretAccessGrant`s e remove `McpServerAssignment`s do usuário.
- **Secrets restritos:** consulte [RESTRICTED_SECRETS.md](RESTRICTED_SECRETS.md) para as regras de concessão explícita (`SecretAccessGrant`).

---

## 5. Segurança Web, Nginx e Containers

### 5.1 Headers HTTP (`src/ForgeVault.Web/nginx.conf`)
- `server_tokens off;` (oculta versão do Nginx).
- `X-Frame-Options: DENY` e `Content-Security-Policy` com `frame-ancestors 'none'` (proteção contra clickjacking).
- `X-Content-Type-Options: nosniff` e `Referrer-Policy: no-referrer`.
- `Permissions-Policy: camera=(), microphone=(), geolocation=()`.
- `Content-Security-Policy` restritiva (`default-src 'self'`, liberando apenas origens oficiais do Google reCAPTCHA para `script-src`/`frame-src`/`connect-src` e `data:` para imagens raster).
- `Cache-Control: no-store, no-cache` + `Pragma: no-cache` em `location /api/` (impede cache de secrets descriptografados e tokens).
- `Cache-Control: no-cache` em `/index.html`.
- Rotas de documentação (`/docs`, `/redoc`, `/openapi.json`, `/openapi/v1.json`) retornam `404` explícito.

### 5.2 Validação de Entrada e Frontend
- **Avatar (`PUT /api/v1/auth/me` e `UserMenu.tsx`):** allowlist estrita de imagens raster (`image/png`, `image/jpeg`, `image/webp`) e limite reduzido (`512 KB` base64 / `350 KB` arquivo), bloqueando `data:image/svg+xml` (vetor de XSS armazenado).
- **Redirecionamento pós-login (`LoginPage.tsx`):** valida que `from` começa com `/` e não com `//`.
- **Exibição de secrets:** `useRevealSecret` usa `useMutation` (nunca entra no cache do React Query) e oculta o valor automaticamente após 20 segundos.
- **Sem DOM XSS:** nenhum uso de `dangerouslySetInnerHTML`, `innerHTML` ou `eval`.

### 5.3 Produção, Docker e Rede
- `ASPNETCORE_ENVIRONMENT=Production` no `docker-compose.yml` com `UseExceptionHandler` retornando erro genérico JSON (`internal_server_error`, sem stack traces) e OpenAPI desabilitado em produção.
- `GET /api/v1/system/version` protegido por `.RequireAuthorization()`.
- `.dockerignore` na raiz do repositório impedindo que `.env`, `.git`, `.claude` e `node_modules` sejam copiados para as camadas da imagem `forgevault-api`.
- Todas as portas do `docker-compose.yml` (`5435`, `6379`, `8080`, `4200`) vinculadas exclusivamente a `127.0.0.1` / `[::1]`.

---

## 6. Auditoria

Todas as ações sensíveis (criação/edição/exclusão de organizações, projetos, ambientes, secrets, reveal, rotação, concessão/revogação de papéis e grants, gerenciamento de usuários e service accounts) gravam registros em `audit_logs` com `actor_id`, `actor_type`, `action`, `resource_type`, `resource_id`, `request_id` e `timestamp`. **Valores de secrets em texto plano nunca são gravados em logs nem em `audit_logs`.**

---

## 7. Checklist Operacional de Deploy

Antes de subir ou atualizar produção:

1. Garantir que `/root/project/forgevault/.env` contém:
   - `JWT_SIGNING_KEY` (gerada com `openssl rand -base64 48`, mínimo 44 caracteres).
   - `RECAPTCHA_SITE_KEY` e `RECAPTCHA_SECRET_KEY`.
2. Verificar permissão da Master Key no host: `stat -c '%a %U' /root/.forgevault/master.key` deve retornar `600 root`.
3. Rebuildar sempre via `docker compose up -d --build` a partir da raiz do repositório (garantindo que `.env` seja lido para `VITE_RECAPTCHA_SITE_KEY` e `JWT_SIGNING_KEY`).
4. Validar após o deploy:
   - `GET /health/live` e `GET /health/ready` retornam `200`.
   - `GET /api/v1/system/version` sem token retorna `401`.
   - `curl -sSI http://127.0.0.1:4200/` retorna `Content-Security-Policy`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff` e sem versão no header `Server`.

---

## 8. Roadmap de Segurança (Itens Pendentes)

Os itens abaixo estão mapeados e aguardam priorização/definição:

1. **Controle de acesso e liberação de agentes (MCP):**
   - Fluxo dedicado de liberação de acesso para agentes antes de endurecer `secret.metadata`, `credential.request`, `mcp.render_config` e `admin.mcp.assign` (incluindo validação de `secretId` por organização no `admin.mcp.assign` / `McpAssignmentRenderer` e exigência de `RequireMfa` no render de usuários humanos).
   - Escopo por organização em endpoints `GET` de listagem e governança (`AuditEndpoints`, `OrganizationEndpoints`, `ProjectEndpoints`, `EnvironmentEndpoints`, `UserEndpoints`).
2. **Hardening estrutural de infraestrutura e criptografia:**
   - Migrar refresh token de `localStorage` para cookie `HttpOnly; Secure; SameSite=Strict` (mantendo access token apenas em memória).
   - Converter `deploy/docker/Dockerfile.api` para multi-stage (`aspnet:10.0`) rodando como usuário não-root e migrar o frontend para `nginx-unprivileged` + `cap_drop: ["ALL"]` + `no-new-privileges:true`.
   - Rotacionar senha do PostgreSQL para variável em `.env` e proteger/remover exposição local do Redis.
   - Adicionar AAD (Associated Authenticated Data) na criptografia AES-256-GCM e controle anti-replay de TOTP na janela de 90s.
