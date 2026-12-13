using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ForgeVault.Application.Auth;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using ForgeVault.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.E2E.Tests;

// M8 (docs/modules/09_FORGEHUB_FORGEROUTER_MCP_INTEGRATION.md): the MCP surface at /mcp must
// enforce the exact same RBAC + audit invariants as the REST API, since VaultTools reuses the
// same IPermissionChecker/AuditLogFactory calls. These tests are the MCP-shaped equivalent of
// RbacRevealAuditTests (ForgeVault.Security.Tests) — authorized calls succeed and audit,
// unauthorized calls are denied and still audit, and no response or audit row ever leaks a
// secret value.
public sealed class McpToolsTests(IsolatedWebApplicationFactory factory) : IClassFixture<IsolatedWebApplicationFactory>
{
    [Fact]
    public async Task ToolsList_ReturnsAllPlannedTools()
    {
        var (client, ownerId) = await CreateAuthenticatedClientAsync();
        _ = ownerId;

        var names = await ListToolNamesAsync(client);

        Assert.Equal(
            new[]
            {
                "admin.agent.register", "admin.agent.rename", "admin.audit.search", "admin.environment.create", "admin.mcp.assign", "admin.mcp.register",
                "admin.mcp.revoke_assignment", "admin.project.create", "admin.role.grant", "admin.role.revoke",
                "admin.secret.create", "admin.secret.grant_access", "admin.secret.impact", "admin.secret.revoke",
                "admin.secret.revoke_access", "admin.secret.rotate", "admin.secret.set_restriction", "admin.secret.update",
                "capability.check", "credential.request", "environment.list", "mcp.render_config",
                "organization.list", "project.list", "secret.list", "secret.metadata",
            },
            names.OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task DiscoveryTools_ScopeServiceAccountToAssignedOrganizationOnly()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var museEnvId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        var (museOrgId, museProjectId) = await OrganizationAndProjectOfAsync(museEnvId);
        var otherEnvId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        var (otherOrgId, otherProjectId) = await OrganizationAndProjectOfAsync(otherEnvId);

        var (_, museSecretText) = await CallToolAsync(owner, "admin.secret.create", new { environmentId = museEnvId, name = "MUSE_KEY", type = "ApiKey", value = "muse-val" });
        var museSecretId = JsonDocument.Parse(museSecretText!).RootElement.GetProperty("id").GetGuid();
        var (_, otherSecretText) = await CallToolAsync(owner, "admin.secret.create", new { environmentId = otherEnvId, name = "OTHER_KEY", type = "ApiKey", value = "other-val" });
        var otherSecretId = JsonDocument.Parse(otherSecretText!).RootElement.GetProperty("id").GetGuid();

        var (_, registerText) = await CallToolAsync(owner, "admin.agent.register", new
        {
            name = $"muse-{Guid.NewGuid():N}"[..20],
            scopeType = "Organization",
            scopeId = museOrgId,
        });
        var token = JsonDocument.Parse(registerText!).RootElement.GetProperty("token").GetString();

        var muse = factory.CreateClient();
        muse.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // organization.list returns ONLY the assigned organization.
        var (orgErr, orgText) = await CallToolAsync(muse, "organization.list", new { });
        Assert.False(orgErr, orgText);
        var orgIds = JsonDocument.Parse(orgText!).RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(museOrgId, orgIds);
        Assert.DoesNotContain(otherOrgId, orgIds);

        // project.list works for assigned org, forbidden for other org.
        var (projErr, projText) = await CallToolAsync(muse, "project.list", new { organizationId = museOrgId });
        Assert.False(projErr, projText);
        Assert.Contains(museProjectId, JsonDocument.Parse(projText!).RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
        var (otherProjErr, _) = await CallToolAsync(muse, "project.list", new { organizationId = otherOrgId });
        Assert.True(otherProjErr);

        // environment.list works for assigned project, forbidden for other project.
        var (envErr, envText) = await CallToolAsync(muse, "environment.list", new { projectId = museProjectId });
        Assert.False(envErr, envText);
        Assert.Contains(museEnvId, JsonDocument.Parse(envText!).RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
        var (otherEnvErr, _) = await CallToolAsync(muse, "environment.list", new { projectId = otherProjectId });
        Assert.True(otherEnvErr);

        // secret.list returns ONLY secrets in assigned org and never leaks values.
        var (secErr, secText) = await CallToolAsync(muse, "secret.list", new { });
        Assert.False(secErr, secText);
        var secretIds = JsonDocument.Parse(secText!).RootElement.EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(museSecretId, secretIds);
        Assert.DoesNotContain(otherSecretId, secretIds);
        Assert.DoesNotContain("muse-val", secText!, StringComparison.Ordinal);
        Assert.DoesNotContain("other-val", secText!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminProjectAndEnvironmentCreate_RequireOrganizationAdmin_AndAudit()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var existingEnvironmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        var (organizationId, existingProjectId) = await OrganizationAndProjectOfAsync(existingEnvironmentId);

        var (stranger, _) = await CreateAuthenticatedClientAsync();
        var (strangerIsError, strangerText) = await CallToolAsync(stranger, "admin.project.create", new { organizationId, name = "nope", slug = "nope" });
        Assert.True(strangerIsError);
        Assert.Contains("forbidden", strangerText, StringComparison.Ordinal);
        var (strangerEnvIsError, _) = await CallToolAsync(stranger, "admin.environment.create", new { projectId = existingProjectId, name = "Staging", slug = "staging" });
        Assert.True(strangerEnvIsError);

        var (projectIsError, projectText) = await CallToolAsync(owner, "admin.project.create", new { organizationId, name = "Moodle", slug = "moodle" });
        Assert.False(projectIsError, projectText);
        var projectId = JsonDocument.Parse(projectText!).RootElement.GetProperty("id").GetGuid();

        var (dupIsError, dupText) = await CallToolAsync(owner, "admin.project.create", new { organizationId, name = "Moodle 2", slug = "moodle" });
        Assert.True(dupIsError);
        Assert.Contains("project_slug_taken", dupText, StringComparison.Ordinal);

        var (badKindIsError, badKindText) = await CallToolAsync(owner, "admin.environment.create", new { projectId, name = "Prod", slug = "prod" });
        Assert.True(badKindIsError);
        Assert.Contains("unknown_environment_kind", badKindText, StringComparison.Ordinal);

        var (envIsError, envText) = await CallToolAsync(owner, "admin.environment.create", new { projectId, name = "Production", slug = "production" });
        Assert.False(envIsError, envText);
        var environmentId = JsonDocument.Parse(envText!).RootElement.GetProperty("id").GetGuid();

        var (dupEnvIsError, dupEnvText) = await CallToolAsync(owner, "admin.environment.create", new { projectId, name = "Production", slug = "prod2" });
        Assert.True(dupEnvIsError);
        Assert.Contains("environment_already_exists", dupEnvText, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        Assert.True(await db.AuditLogs.AnyAsync(a => a.ResourceId == projectId && a.Action == "PROJECT_CREATE"));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.ResourceId == environmentId && a.Action == "ENVIRONMENT_CREATE"));
        Assert.False(await db.RoleAssignments.AnyAsync(r => r.ScopeType == RoleScopeType.Project && r.ScopeId == projectId));
    }

    [Fact]
    public async Task AdminAgentRename_KeepsTokenAndGrants_EnforcesStandardName_AndAudits()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        var (_, registerText) = await CallToolAsync(owner, "admin.agent.register", new { name = $"legacy-{Guid.NewGuid():N}", scopeType = "Environment", scopeId = environmentId });
        var registration = JsonDocument.Parse(registerText!).RootElement;
        var accountId = registration.GetProperty("serviceAccountId").GetGuid();
        var oldName = registration.GetProperty("name").GetString();
        var agentToken = registration.GetProperty("token").GetString();
        var newName = $"aramis-{Guid.NewGuid():N}"[..23];

        foreach (var bad in new[] { "Aramis", "coreti_dartan", "coreti dartan", "-aramis", "aramis-", "agent:aramis", "service:", "bot:aramis" })
        {
            var (badIsError, badText) = await CallToolAsync(owner, "admin.agent.rename", new { serviceAccountId = accountId, name = bad });
            Assert.True(badIsError, bad);
            Assert.Contains("invalid_name", badText, StringComparison.Ordinal);
        }

        var (stranger, _) = await CreateAuthenticatedClientAsync();
        var (strangerIsError, strangerText) = await CallToolAsync(stranger, "admin.agent.rename", new { serviceAccountId = accountId, name = newName });
        Assert.True(strangerIsError);
        Assert.Contains("forbidden", strangerText, StringComparison.Ordinal);

        var (renameIsError, renameText) = await CallToolAsync(owner, "admin.agent.rename", new { serviceAccountId = accountId, name = newName });
        Assert.False(renameIsError, renameText);
        Assert.Equal(newName, JsonDocument.Parse(renameText!).RootElement.GetProperty("name").GetString());

        var (_, otherText) = await CallToolAsync(owner, "admin.agent.register", new { name = $"other-{Guid.NewGuid():N}", scopeType = "Environment", scopeId = environmentId });
        var otherId = JsonDocument.Parse(otherText!).RootElement.GetProperty("serviceAccountId").GetGuid();
        var (takenIsError, takenText) = await CallToolAsync(owner, "admin.agent.rename", new { serviceAccountId = otherId, name = newName });
        Assert.True(takenIsError);
        Assert.Contains("service_account_name_taken", takenText, StringComparison.Ordinal);

        // Same token, same grants after the rename.
        var agent = factory.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);
        var (createIsError, createText) = await CallToolAsync(agent, "admin.secret.create", new { environmentId, name = "AFTER_RENAME", type = "ApiKey", value = "v" });
        Assert.False(createIsError, createText);

        var rest = await owner.PatchAsJsonAsync($"/api/v1/service-accounts/{accountId}", new { name = "service:invalid name" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rest.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var log = await db.AuditLogs.SingleAsync(a => a.ResourceId == accountId && a.Action == "SERVICE_ACCOUNT_RENAME");
        Assert.Contains(oldName!, log.Metadata, StringComparison.Ordinal);
        Assert.Contains(newName, log.Metadata, StringComparison.Ordinal);
        Assert.DoesNotContain(agentToken!, log.Metadata, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_WithoutBearerToken_Is401()
    {
        var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonRpcContent("tools/list", new { }) };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminSecretCreate_ThenCredentialRequest_Authorized_RevealsValue_AndAudits()
    {
        const string secretValue = "sk-mcp-e2e-do-not-leak-7a21";

        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var (createIsError, createText) = await CallToolAsync(owner, "admin.secret.create", new
        {
            environmentId,
            name = "OPENAI_API_KEY",
            type = "ApiKey",
            value = secretValue,
        });
        Assert.False(createIsError);
        var created = JsonDocument.Parse(createText!).RootElement;
        var secretId = created.GetProperty("id").GetGuid();
        Assert.Equal("Active", created.GetProperty("status").GetString());

        var (revealIsError, revealText) = await CallToolAsync(owner, "credential.request", new
        {
            secretId,
            taskId = "task-42",
            onBehalfOfAgent = "agent-hermes",
            runtimeSessionRef = "sess-1",
        });
        Assert.False(revealIsError);
        var envelope = JsonDocument.Parse(revealText!).RootElement;
        Assert.Equal("REVEAL", envelope.GetProperty("accessMode").GetString());
        Assert.Equal(secretValue, envelope.GetProperty("credentials").GetProperty("value").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();

        var revealLog = await db.AuditLogs.SingleAsync(a => a.ResourceId == secretId && a.Action == "SECRET_REVEAL");
        Assert.Contains("task-42", revealLog.Metadata, StringComparison.Ordinal);
        Assert.Contains("agent-hermes", revealLog.Metadata, StringComparison.Ordinal);
        Assert.DoesNotContain(secretValue, revealLog.Metadata, StringComparison.Ordinal);

        var createLog = await db.AuditLogs.SingleAsync(a => a.ResourceId == secretId && a.Action == "SECRET_CREATE");
        Assert.DoesNotContain(secretValue, createLog.Metadata, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CredentialRequest_Unauthorized_Denies_AndAudits_NoLeak()
    {
        const string secretValue = "sk-mcp-e2e-stranger-cannot-see-this";

        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var (stranger, _) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var createResponse = await owner.PostAsJsonAsync("/api/v1/secrets", new
        {
            environmentId,
            name = "OPENAI_API_KEY",
            type = "ApiKey",
            provider = "openai",
            description = (string?)null,
            value = secretValue,
            expiresAt = (DateTimeOffset?)null,
        });
        var secret = await createResponse.Content.ReadFromJsonAsync<IdResponse>();

        var (isError, text) = await CallToolAsync(stranger, "credential.request", new { secretId = secret!.Id });

        Assert.True(isError);
        Assert.Contains("forbidden", text, StringComparison.Ordinal);
        Assert.DoesNotContain(secretValue, text!, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var deniedLog = await db.AuditLogs.SingleAsync(a => a.ResourceId == secret.Id && a.Action == "FAILED_ACCESS");
        Assert.DoesNotContain(secretValue, deniedLog.Metadata, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminSecretRevoke_BlocksSubsequentCredentialRequestAndRotate_ButIsIdempotent()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var createResponse = await owner.PostAsJsonAsync("/api/v1/secrets", new
        {
            environmentId,
            name = "OPENAI_API_KEY",
            type = "ApiKey",
            provider = "openai",
            description = (string?)null,
            value = "sk-mcp-e2e-revoke-me",
            expiresAt = (DateTimeOffset?)null,
        });
        var secret = await createResponse.Content.ReadFromJsonAsync<IdResponse>();

        var (revokeIsError, revokeText) = await CallToolAsync(owner, "admin.secret.revoke", new { secretId = secret!.Id });
        Assert.False(revokeIsError);
        Assert.Equal("Revoked", JsonDocument.Parse(revokeText!).RootElement.GetProperty("status").GetString());

        var (rereadIsError, _) = await CallToolAsync(owner, "credential.request", new { secretId = secret.Id });
        Assert.True(rereadIsError);

        var (rotateIsError, rotateText) = await CallToolAsync(owner, "admin.secret.rotate", new { secretId = secret.Id, value = "sk-new-value" });
        Assert.True(rotateIsError);
        Assert.Contains("secret_not_active", rotateText, StringComparison.Ordinal);

        // Idempotent: revoking an already-revoked secret is not an error.
        var (secondRevokeIsError, _) = await CallToolAsync(owner, "admin.secret.revoke", new { secretId = secret.Id });
        Assert.False(secondRevokeIsError);
    }

    [Fact]
    public async Task AdminAuditSearch_DeniesReadOnlyRole_AllowsAuditor_NeverLeaksSecretValues()
    {
        const string secretValue = "sk-mcp-e2e-audit-search-secret";

        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var (readOnly, readOnlyId) = await CreateAuthenticatedClientAsync();
        var (auditor, auditorId) = await CreateAuthenticatedClientAsync();

        var orgResponse = await owner.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"acme-{Guid.NewGuid():N}",
            slug = $"acme-{Guid.NewGuid():N}",
        });
        var organization = await orgResponse.Content.ReadFromJsonAsync<IdResponse>();
        await GrantRoleAsync(ownerId, Role.Owner, RoleScopeType.Organization, organization!.Id);
        await GrantRoleAsync(readOnlyId, Role.ReadOnly, RoleScopeType.Organization, organization.Id);
        await GrantRoleAsync(auditorId, Role.Auditor, RoleScopeType.Organization, organization.Id);

        var projectResponse = await owner.PostAsJsonAsync(
            $"/api/v1/organizations/{organization.Id}/projects", new { name = "proj", slug = "proj" });
        var project = await projectResponse.Content.ReadFromJsonAsync<IdResponse>();
        var environmentResponse = await owner.PostAsJsonAsync(
            $"/api/v1/projects/{project!.Id}/environments", new { name = "Production", slug = "production" });
        var environment = await environmentResponse.Content.ReadFromJsonAsync<IdResponse>();

        var createResponse = await owner.PostAsJsonAsync("/api/v1/secrets", new
        {
            environmentId = environment!.Id,
            name = "OPENAI_API_KEY",
            type = "ApiKey",
            provider = "openai",
            description = (string?)null,
            value = secretValue,
            expiresAt = (DateTimeOffset?)null,
        });
        var secret = await createResponse.Content.ReadFromJsonAsync<IdResponse>();

        // ReadOnly has no AuditRead — corrects the pre-M8 gap where Auditor (and everyone
        // else) had zero permissions; this proves the matrix actually denies non-Auditor roles.
        var (deniedIsError, deniedText) = await CallToolAsync(readOnly, "admin.audit.search", new { resourceId = secret!.Id });
        Assert.True(deniedIsError);
        Assert.Contains("forbidden", deniedText, StringComparison.Ordinal);

        var (allowedIsError, allowedText) = await CallToolAsync(auditor, "admin.audit.search", new { resourceId = secret.Id });
        Assert.False(allowedIsError);
        Assert.DoesNotContain(secretValue, allowedText!, StringComparison.Ordinal);

        var page = JsonDocument.Parse(allowedText!).RootElement;
        Assert.True(page.GetProperty("total").GetInt32() >= 1);
    }

    [Fact]
    public async Task AdminAgentRegister_ThenTheAgentRegistersItsOwnCredential_EndToEnd()
    {
        // This is the actual onboarding loop the M9 tools exist for: an Owner/Admin
        // registers an agent identity in one call (ServiceAccount + token + role grant),
        // and the agent then uses ITS OWN freshly-issued token — not the owner's — to
        // register a credential it already holds, via admin.secret.create.
        const string credentialValue = "sk-agent-holds-this-already";

        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var (deniedRegisterIsError, _) = await CallToolAsync(owner, "admin.agent.register", new
        {
            name = $"agent-{Guid.NewGuid():N}",
            scopeType = "Environment",
            scopeId = Guid.NewGuid(),
        });
        Assert.True(deniedRegisterIsError); // scope_not_found for a random environment id.

        var (registerIsError, registerText) = await CallToolAsync(owner, "admin.agent.register", new
        {
            name = $"agent-{Guid.NewGuid():N}",
            scopeType = "Environment",
            scopeId = environmentId,
        });
        Assert.False(registerIsError);
        var registration = JsonDocument.Parse(registerText!).RootElement;
        var agentToken = registration.GetProperty("token").GetString();
        Assert.StartsWith("fv_sa_", agentToken, StringComparison.Ordinal);
        Assert.Equal("Agent", registration.GetProperty("role").GetString());

        var agentClient = factory.CreateClient();
        agentClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);

        var (createIsError, createText) = await CallToolAsync(agentClient, "admin.secret.create", new
        {
            environmentId,
            name = "AGENT_OWN_CREDENTIAL",
            type = "ApiKey",
            value = credentialValue,
        });
        Assert.False(createIsError);
        var created = JsonDocument.Parse(createText!).RootElement;
        var secretId = created.GetProperty("id").GetGuid();

        // The agent cannot grant itself (or anyone else) a role — RoleAssignmentWrite was
        // never part of what admin.agent.register granted it.
        var (escalationIsError, escalationText) = await CallToolAsync(agentClient, "admin.role.grant", new
        {
            identityId = registration.GetProperty("serviceAccountId").GetGuid(),
            role = "Owner",
            scopeType = "Environment",
            scopeId = environmentId,
        });
        Assert.True(escalationIsError);
        Assert.Contains("forbidden", escalationText, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var createLog = await db.AuditLogs.SingleAsync(a => a.ResourceId == secretId && a.Action == "SECRET_CREATE");
        Assert.Equal(registration.GetProperty("serviceAccountId").GetGuid().ToString(), createLog.ActorId);
        Assert.Equal(AuditActorType.Service, createLog.ActorType);
    }

    [Fact]
    public async Task AdminRoleGrantAndRevoke_ViaMcp_AreRbacGated()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var (stranger, _) = await CreateAuthenticatedClientAsync();
        var (_, granteeId) = await CreateAuthenticatedClientAsync();
        var environmentId = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var (deniedIsError, deniedText) = await CallToolAsync(stranger, "admin.role.grant", new
        {
            identityId = granteeId,
            role = "Developer",
            scopeType = "Environment",
            scopeId = environmentId,
        });
        Assert.True(deniedIsError);
        Assert.Contains("forbidden", deniedText, StringComparison.Ordinal);

        var (grantIsError, grantText) = await CallToolAsync(owner, "admin.role.grant", new
        {
            identityId = granteeId,
            role = "Developer",
            scopeType = "Environment",
            scopeId = environmentId,
        });
        Assert.False(grantIsError);
        var grant = JsonDocument.Parse(grantText!).RootElement;
        var assignmentId = grant.GetProperty("id").GetGuid();
        Assert.Equal("active", grant.GetProperty("status").GetString());

        var (revokeIsError, revokeText) = await CallToolAsync(owner, "admin.role.revoke", new { roleAssignmentId = assignmentId });
        Assert.False(revokeIsError);
        Assert.Equal("revoked", JsonDocument.Parse(revokeText!).RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task AdminMcpRegisterAssignRevoke_ViaMcp_AreRbacGated_AndEnforceRoleAssignmentInvariant()
    {
        // docs/modules/11_MCP_REGISTRY.md §13 AC-01/AC-02/AC-03, on the MCP tool surface
        // (admin.mcp.register/assign/revoke_assignment) — the REST equivalents are covered by
        // ForgeVault.Security.Tests.McpRegistryEndpointTests.
        var (owner, ownerId) = await CreateAuthenticatedClientAsync();
        var (stranger, _) = await CreateAuthenticatedClientAsync();
        var (_, agentId) = await CreateAuthenticatedClientAsync(); // No RoleAssignment granted yet — needed for AC-03.

        var orgResponse = await owner.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"acme-{Guid.NewGuid():N}",
            slug = $"acme-{Guid.NewGuid():N}",
        });
        var organization = await orgResponse.Content.ReadFromJsonAsync<IdResponse>();
        await GrantRoleAsync(ownerId, Role.Owner, RoleScopeType.Organization, organization!.Id);

        // AC-02 (register leg): denied without McpRegistryWrite.
        var (deniedRegisterIsError, deniedRegisterText) = await CallToolAsync(stranger, "admin.mcp.register", new
        {
            organizationId = organization.Id,
            name = $"forgehub-{Guid.NewGuid():N}",
            transport = "Stdio",
            command = "forgehub-mcp-server",
        });
        Assert.True(deniedRegisterIsError);
        Assert.Contains("forbidden", deniedRegisterText, StringComparison.Ordinal);

        // AC-01: Owner registers successfully and it is audited.
        var (registerIsError, registerText) = await CallToolAsync(owner, "admin.mcp.register", new
        {
            organizationId = organization.Id,
            name = $"forgehub-{Guid.NewGuid():N}",
            transport = "Stdio",
            command = "forgehub-mcp-server",
        });
        Assert.False(registerIsError);
        var definitionId = JsonDocument.Parse(registerText!).RootElement.GetProperty("id").GetGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            await db.AuditLogs.SingleAsync(a => a.ResourceId == definitionId && a.Action == "MCP_SERVER_REGISTERED");
        }

        // AC-02 (assign leg): denied without McpRegistryWrite.
        var (deniedAssignIsError, deniedAssignText) = await CallToolAsync(stranger, "admin.mcp.assign", new
        {
            identityId = agentId,
            mcpServerDefinitionId = definitionId,
            paramValuesJson = "{}",
        });
        Assert.True(deniedAssignIsError);
        Assert.Contains("forbidden", deniedAssignText, StringComparison.Ordinal);

        // AC-03: the target identity has no active RoleAssignment anywhere yet.
        var (noRoleIsError, noRoleText) = await CallToolAsync(owner, "admin.mcp.assign", new
        {
            identityId = agentId,
            mcpServerDefinitionId = definitionId,
            paramValuesJson = "{}",
        });
        Assert.True(noRoleIsError);
        Assert.Contains("identity_has_no_role_assignment", noRoleText, StringComparison.Ordinal);

        await GrantRoleAsync(agentId, Role.Developer, RoleScopeType.Organization, organization.Id);

        var (assignIsError, assignText) = await CallToolAsync(owner, "admin.mcp.assign", new
        {
            identityId = agentId,
            mcpServerDefinitionId = definitionId,
            paramValuesJson = "{}",
        });
        Assert.False(assignIsError);
        var assignmentId = JsonDocument.Parse(assignText!).RootElement.GetProperty("id").GetGuid();

        // AC-02 (revoke leg): denied without McpRegistryWrite.
        var (deniedRevokeIsError, deniedRevokeText) = await CallToolAsync(stranger, "admin.mcp.revoke_assignment", new { mcpAssignmentId = assignmentId });
        Assert.True(deniedRevokeIsError);
        Assert.Contains("forbidden", deniedRevokeText, StringComparison.Ordinal);
    }

    private static async Task<List<string>> ListToolNamesAsync(HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonRpcContent("tools/list", new { }) };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var root = await ParseSseJsonRpcResponseAsync(response);

        return root.GetProperty("result").GetProperty("tools")
            .EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!)
            .ToList();
    }

    private static async Task<(bool IsError, string? Text)> CallToolAsync(HttpClient client, string toolName, object arguments)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonRpcContent("tools/call", new { name = toolName, arguments }),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var root = await ParseSseJsonRpcResponseAsync(response);

        var result = root.GetProperty("result");
        var isError = result.TryGetProperty("isError", out var errorProp) && errorProp.GetBoolean();
        var text = result.GetProperty("content")[0].GetProperty("text").GetString();
        return (isError, text);
    }

    private static async Task<JsonElement> ParseSseJsonRpcResponseAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var dataLine = body
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Single(line => line.StartsWith("data:", StringComparison.Ordinal));

        return JsonDocument.Parse(dataLine["data:".Length..].Trim()).RootElement;
    }

    private static StringContent JsonRpcContent(string method, object @params) =>
        new(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params }), System.Text.Encoding.UTF8, "application/json");

    private async Task<Guid> CreateOrgProjectEnvironmentAsync(HttpClient client, Guid ownerId)
    {
        var orgResponse = await client.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"acme-{Guid.NewGuid():N}",
            slug = $"acme-{Guid.NewGuid():N}",
        });
        var organization = await orgResponse.Content.ReadFromJsonAsync<IdResponse>();
        await GrantRoleAsync(ownerId, Role.Owner, RoleScopeType.Organization, organization!.Id);

        var projectResponse = await client.PostAsJsonAsync(
            $"/api/v1/organizations/{organization.Id}/projects", new { name = "proj", slug = "proj" });
        var project = await projectResponse.Content.ReadFromJsonAsync<IdResponse>();

        var environmentResponse = await client.PostAsJsonAsync(
            $"/api/v1/projects/{project!.Id}/environments", new { name = "Production", slug = "production" });
        var environment = await environmentResponse.Content.ReadFromJsonAsync<IdResponse>();

        return environment!.Id;
    }

    private async Task<(Guid OrganizationId, Guid ProjectId)> OrganizationAndProjectOfAsync(Guid environmentId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var row = await db.Environments.Where(e => e.Id == environmentId)
            .Select(e => new { e.ProjectId, e.Project!.OrganizationId }).SingleAsync();
        return (row.OrganizationId, row.ProjectId);
    }

    private async Task GrantRoleAsync(Guid identityId, Role role, RoleScopeType scopeType, Guid scopeId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();

        db.RoleAssignments.Add(new RoleAssignment
        {
            Id = Guid.NewGuid(),
            IdentityId = identityId,
            Role = role,
            ScopeType = scopeType,
            ScopeId = scopeId,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await db.SaveChangesAsync();
    }

    private async Task<(HttpClient Client, Guid UserId)> CreateAuthenticatedClientAsync()
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        const string password = "correct horse battery staple";
        var userId = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTimeOffset.UtcNow;

            db.Users.Add(new User
            {
                Id = userId,
                Email = email,
                PasswordHash = hasher.Hash(password),
                CreatedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        var login = await loginResponse.Content.ReadFromJsonAsync<LoginResponseDto>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return (client, userId);
    }

    private sealed record LoginResponseDto(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

    private sealed record IdResponse(Guid Id);
}
