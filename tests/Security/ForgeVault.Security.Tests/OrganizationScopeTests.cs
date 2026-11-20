using System.Net;
using System.Net.Http.Json;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.Security.Tests;

public sealed class OrganizationScopeTests(LoggingWebApplicationFactory factory) : IClassFixture<LoggingWebApplicationFactory>
{
    [Fact]
    public async Task AdminOfOneOrganizationCannotChangeOrDeleteAnother()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (admin, adminId) = await helper.CreateAuthenticatedClientAsync();
        var (other, otherId) = await helper.CreateAuthenticatedClientAsync();
        await helper.GrantOwnerAtNewOrganizationAsync(admin, adminId);
        var otherOrganizationId = await helper.GrantOwnerAtNewOrganizationAsync(other, otherId);

        var update = await admin.PutAsJsonAsync($"/api/v1/organizations/{otherOrganizationId}", new
        {
            name = "Unauthorized change",
        });
        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);

        var delete = await admin.DeleteAsync($"/api/v1/organizations/{otherOrganizationId}");
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }

    [Fact]
    public async Task ExistingOwnerCreatingNewOrganizationCanDeleteItAndRoleAssignmentIsRevoked()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (owner, ownerId) = await helper.CreateAuthenticatedClientAsync();
        await helper.GrantOwnerAtNewOrganizationAsync(owner, ownerId);

        var create = await owner.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"creator-org-{Guid.NewGuid():N}",
            slug = $"creator-org-{Guid.NewGuid():N}",
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<OrganizationIdResponse>();
        Assert.NotNull(created);

        var delete = await owner.DeleteAsync($"/api/v1/organizations/{created!.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var getAfterDelete = await owner.GetAsync($"/api/v1/organizations/{created.Id}");
        Assert.Equal(HttpStatusCode.NotFound, getAfterDelete.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var assignments = await db.RoleAssignments
            .Where(r => r.ScopeType == RoleScopeType.Organization && r.ScopeId == created.Id)
            .ToListAsync();
        Assert.Single(assignments);
        Assert.NotNull(assignments[0].RevokedAt);
    }

    [Fact]
    public async Task UnprivilegedUserCreatingOrganizationDoesNotGainOwnerOrPlatformAuditAccess()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (stranger, strangerId) = await helper.CreateAuthenticatedClientAsync();

        var create = await stranger.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"unpriv-org-{Guid.NewGuid():N}",
            slug = $"unpriv-org-{Guid.NewGuid():N}",
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<OrganizationIdResponse>();
        Assert.NotNull(created);

        var auditResponse = await stranger.GetAsync("/api/v1/audit");
        Assert.Equal(HttpStatusCode.Forbidden, auditResponse.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        Assert.False(await db.RoleAssignments.AnyAsync(r => r.IdentityId == strangerId && r.ScopeId == created!.Id));
    }

    private sealed record OrganizationIdResponse(Guid Id);
}
