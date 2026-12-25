# Changelog — ForgeVault

Todas as alterações notáveis do **ForgeVault** são documentadas neste arquivo.
O projeto segue **Versionamento Semântico ([SemVer](https://semver.org/lang/pt-BR/))** no formato `MAJOR.MINOR.PATCH`, tendo o arquivo `VERSION` na raiz do repositório como fonte única de verdade.

## [0.2.1] - 2026-12-25

### Segurança
- Remediação dos 24 alertas do GitHub Dependabot no frontend (vite >=6.4.6, vitest >=4.1.12, react-router-dom >=7.18.4, zod >=4.6.6, @hookform/resolvers >=5.9.2, esbuild >=0.25.0, postcss-selector-parser >=6.1.6 e source-map-js >=1.2.2; npm audit com 0 vulnerabilidades).

## [0.2.0] - 2026-12-25

### Adicionado
- Sistema completo de **Controle de Versões** com `CHANGELOG.md` canônico e script automatizado `scripts/bump_version.py` (`--check`, `patch`, `minor`, `major`).
- Nova página **Version Control** (`/version`) no menu **Governance** com paridade Backend vs Painel Web, commit Git, data de build, PostgreSQL, migrations EF Core, checagem ativa de atualização do bundle e histórico completo de releases.
- Badge permanente da versão (`ForgeVault v0.2.0`) no rodapé do sidebar e banner automático `NewVersionBanner` no padrão Darckware para detectar novos deploys em produção.

### Alterado
- Endpoint `GET /api/v1/system/version` enriquecido de forma retrocompatível com `releaseDate`, `migrationsBundledCount`, `environment`, `runtimeVersion`, `components` e `changelog`, além de fallback automático para o arquivo `VERSION`.
- URL canônica do repositório corrigida para `https://github.com/darckware/forgevault`.

## [0.1.0] - 2026-09-14

### Adicionado
- Cofre criptográfico corporativo (AES-256-GCM) com organizações, projetos, ambientes, versionamento de segredos e grants granulares.
- Gestão de usuários, Service Accounts, RBAC por escopo e auditoria completa (`/audit`).
- Links descartáveis de captura segura de segredos (`/capture/:token`) com botão de colar da área de transferência e exclusão de segredos (`DELETE /api/v1/secrets/{id}`).
- Proxy `/mcp` e ferramentas MCP com descoberta por escopo e guia interativo **MCP Config**.
- Tela de login com pipeline Zero-Trust animado, reCAPTCHA e endpoint inicial `GET /api/v1/system/version`.
