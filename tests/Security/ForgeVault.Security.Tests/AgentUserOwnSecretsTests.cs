using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ForgeVault.Application.Auth;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.Security.Tests;

// Login accounts (Users table) with AccessProfile == Agent may only reach credentials they
// created themselves (Secret.OwnerId). Scope roles still decide WHERE they may create, but
// never give them other people's secrets. An explicit SecretAccessGrant from an Admin still
// allows reading that one secret, never managing it. Non-Agent users keep the old behavior.
public sealed class AgentUserOwnSecretsTests(LoggingWebApplicationFactory factory) : IClassFixture<LoggingWebApplicationFactory>
{
    [Fact]
    public async Task AgentUser_SeesAndManagesOnlyOwnSecrets()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Admin);
        var (agent, agentId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Agent);
        var environment = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        await GrantRoleAsync(agentId, Role.Agent, RoleScopeType.Environment, environment);

        var othersSecret = await CreateSecretAsync(owner, environment, "OWNER_SECRET", $"v-{Guid.NewGuid():N}");
        var ownSecret = await CreateSecretAsync(agent, environment, "AGENT_SECRET", $"v-{Guid.NewGuid():N}");

        var list = await agent.GetFromJsonAsync<List<IdResponse>>($"/api/v1/secrets?environmentId={environment}");
        Assert.Contains(list!, s => s.Id == ownSecret);
        Assert.DoesNotContain(list!, s => s.Id == othersSecret);

        // Own secret: full access.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/v1/secrets/{ownSecret}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/v1/secrets/{ownSecret}/value")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PutAsJsonAsync($"/api/v1/secrets/{ownSecret}", new { value = "updated" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/v1/secrets/{ownSecret}/rotate", new { value = "rotated" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/v1/secrets/{ownSecret}/impact")).StatusCode);

        // Someone else's secret in the same environment: everything forbidden.
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}/versions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}/value")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PutAsJsonAsync($"/api/v1/secrets/{othersSecret}", new { value = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PutAsJsonAsync($"/api/v1/secrets/{othersSecret}/restriction", new { restricted = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync($"/api/v1/secrets/{othersSecret}/rotate", new { value = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}/impact")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}/access-grants")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync($"/api/v1/secrets/{othersSecret}/access-grants", new { identityId = agentId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsync($"/api/v1/secrets/{othersSecret}/revoke", content: null)).StatusCode);
    }

    [Fact]
    public async Task AgentUser_ExplicitGrant_AllowsReadButNotManage()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Admin);
        var (agent, agentId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Agent);
        var environment = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        await GrantRoleAsync(agentId, Role.Agent, RoleScopeType.Environment, environment);
        var othersSecret = await CreateSecretAsync(owner, environment, "SHARED_SECRET", $"v-{Guid.NewGuid():N}");

        var grant = await owner.PostAsJsonAsync($"/api/v1/secrets/{othersSecret}/access-grants", new { identityId = agentId });
        Assert.Equal(HttpStatusCode.Created, grant.StatusCode);

        var list = await agent.GetFromJsonAsync<List<IdResponse>>($"/api/v1/secrets?environmentId={environment}");
        Assert.Contains(list!, s => s.Id == othersSecret);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/v1/secrets/{othersSecret}/value")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync($"/api/v1/secrets/{othersSecret}/rotate", new { value = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsync($"/api/v1/secrets/{othersSecret}/revoke", content: null)).StatusCode);
    }

    [Fact]
    public async Task NonAgentUser_WithSameRole_KeepsScopeWideAccess()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Admin);
        var (regular, regularId) = await CreateAuthenticatedClientAsync(UserAccessProfile.User);
        var environment = await CreateOrgProjectEnvironmentAsync(owner, ownerId);
        await GrantRoleAsync(regularId, Role.Agent, RoleScopeType.Environment, environment);
        var othersSecret = await CreateSecretAsync(owner, environment, "SCOPE_SECRET", $"v-{Guid.NewGuid():N}");

        var list = await regular.GetFromJsonAsync<List<IdResponse>>($"/api/v1/secrets?environmentId={environment}");
        Assert.Contains(list!, s => s.Id == othersSecret);
        Assert.Equal(HttpStatusCode.OK, (await regular.GetAsync($"/api/v1/secrets/{othersSecret}/value")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await regular.PostAsJsonAsync($"/api/v1/secrets/{othersSecret}/rotate", new { value = "x" })).StatusCode);
    }

    [Fact]
    public async Task User_CannotChangeOwnAccessProfile()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Admin);
        await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        var response = await owner.PatchAsJsonAsync($"/api/v1/users/{ownerId}", new { accessProfile = "Agent" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task ChangingUserAccessProfile_SyncsOrganizationRoleAssignment()
    {
        var (owner, ownerId) = await CreateAuthenticatedClientAsync(UserAccessProfile.Admin);
        var (target, targetId) = await CreateAuthenticatedClientAsync(UserAccessProfile.User);
        var environment = await CreateOrgProjectEnvironmentAsync(owner, ownerId);

        Guid orgId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var env = db.Environments.Single(e => e.Id == environment);
            var proj = db.Projects.Single(p => p.Id == env.ProjectId);
            orgId = proj.OrganizationId;
        }

        await GrantRoleAsync(targetId, Role.ReadOnly, RoleScopeType.Organization, orgId);

        // ReadOnly cannot create secrets.
        var deniedCreate = await target.PostAsJsonAsync("/api/v1/secrets", new
        {
            environmentId = environment,
            name = "BEFORE_UPGRADE",
            type = "GenericSecret",
            value = "v1",
        });
        Assert.Equal(HttpStatusCode.Forbidden, deniedCreate.StatusCode);

        // Changing profile from User -> Agent syncs Organization role ReadOnly -> Agent.
        var patch = await owner.PatchAsJsonAsync($"/api/v1/users/{targetId}", new { accessProfile = "Agent" });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        var createdId = await CreateSecretAsync(target, environment, "AFTER_UPGRADE", "v2");
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync($"/api/v1/secrets/{createdId}/value")).StatusCode);
    }

    private async Task<Guid> CreateOrgProjectEnvironmentAsync(HttpClient owner, Guid ownerId)
    {
        var orgResponse = await owner.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"acme-{Guid.NewGuid():N}",
            slug = $"acme-{Guid.NewGuid():N}",
        });
        var organization = await orgResponse.Content.ReadFromJsonAsync<IdResponse>();
        await GrantRoleAsync(ownerId, Role.Owner, RoleScopeType.Organization, organization!.Id);

        var projectResponse = await owner.PostAsJsonAsync(
            $"/api/v1/organizations/{organization.Id}/projects", new { name = "proj", slug = "proj" });
        var project = await projectResponse.Content.ReadFromJsonAsync<IdResponse>();

        var environmentResponse = await owner.PostAsJsonAsync(
            $"/api/v1/projects/{project!.Id}/environments", new { name = "Production", slug = "production" });
        var environment = await environmentResponse.Content.ReadFromJsonAsync<IdResponse>();
        return environment!.Id;
    }

    private static async Task<Guid> CreateSecretAsync(HttpClient client, Guid environmentId, string name, string value)
    {
        var response = await client.PostAsJsonAsync("/api/v1/secrets", new
        {
            environmentId,
            name,
            type = "GenericSecret",
            provider = (string?)null,
            description = (string?)null,
            value,
            expiresAt = (DateTimeOffset?)null,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var secret = await response.Content.ReadFromJsonAsync<IdResponse>();
        return secret!.Id;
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

    private async Task<(HttpClient Client, Guid UserId)> CreateAuthenticatedClientAsync(UserAccessProfile profile)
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
                AccessProfile = profile,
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
