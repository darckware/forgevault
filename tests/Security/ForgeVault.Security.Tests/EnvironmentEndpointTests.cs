using System.Net;
using System.Net.Http.Json;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.Security.Tests;

public sealed class EnvironmentEndpointTests(LoggingWebApplicationFactory factory) : IClassFixture<LoggingWebApplicationFactory>
{
    [Fact]
    public async Task OwnerCanUpdateAndDeleteEnvironment_StrangerIsForbidden_AndDuplicateConflicts()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (owner, ownerId) = await helper.CreateAuthenticatedClientAsync();
        var (stranger, _) = await helper.CreateAuthenticatedClientAsync();
        var organizationId = await helper.GrantOwnerAtNewOrganizationAsync(owner, ownerId);

        var projRes = await owner.PostAsJsonAsync($"/api/v1/organizations/{organizationId}/projects", new
        {
            name = $"proj-{Guid.NewGuid():N}",
            slug = $"proj-{Guid.NewGuid():N}",
        });
        Assert.Equal(HttpStatusCode.Created, projRes.StatusCode);
        var project = await projRes.Content.ReadFromJsonAsync<IdDto>();

        var env1Res = await owner.PostAsJsonAsync($"/api/v1/projects/{project!.Id}/environments", new
        {
            name = "Development",
            slug = "dev",
        });
        Assert.Equal(HttpStatusCode.Created, env1Res.StatusCode);
        var env1 = await env1Res.Content.ReadFromJsonAsync<EnvDto>();

        var env2Res = await owner.PostAsJsonAsync($"/api/v1/projects/{project.Id}/environments", new
        {
            name = "Staging",
            slug = "staging",
        });
        Assert.Equal(HttpStatusCode.Created, env2Res.StatusCode);

        // Stranger cannot update or delete
        var strangerPut = await stranger.PutAsJsonAsync($"/api/v1/environments/{env1!.Id}", new
        {
            name = "Production",
            slug = "prod",
        });
        Assert.Equal(HttpStatusCode.Forbidden, strangerPut.StatusCode);

        var strangerDelete = await stranger.DeleteAsync($"/api/v1/environments/{env1.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, strangerDelete.StatusCode);

        // Duplicate name conflicts
        var dupName = await owner.PutAsJsonAsync($"/api/v1/environments/{env1.Id}", new
        {
            name = "Staging",
            slug = "dev",
        });
        Assert.Equal(HttpStatusCode.Conflict, dupName.StatusCode);

        // Duplicate slug conflicts
        var dupSlug = await owner.PutAsJsonAsync($"/api/v1/environments/{env1.Id}", new
        {
            name = "Development",
            slug = "staging",
        });
        Assert.Equal(HttpStatusCode.Conflict, dupSlug.StatusCode);

        // Owner can update kind and slug
        var updateRes = await owner.PutAsJsonAsync($"/api/v1/environments/{env1.Id}", new
        {
            name = "Production",
            slug = "prod",
        });
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = await updateRes.Content.ReadFromJsonAsync<EnvDto>();
        Assert.Equal("Production", updated!.Name);
        Assert.Equal("prod", updated.Slug);

        // Seed an environment-scoped role assignment and verify delete revokes it
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            db.RoleAssignments.Add(new RoleAssignment
            {
                Id = Guid.NewGuid(),
                IdentityId = ownerId,
                Role = Role.Developer,
                ScopeType = RoleScopeType.Environment,
                ScopeId = env1.Id,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var deleteRes = await owner.DeleteAsync($"/api/v1/environments/{env1.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var envAssignment = await db.RoleAssignments
                .SingleAsync(r => r.ScopeType == RoleScopeType.Environment && r.ScopeId == env1.Id);
            Assert.NotNull(envAssignment.RevokedAt);
        }
    }

    private sealed record IdDto(Guid Id);
    private sealed record EnvDto(Guid Id, string Name, string Slug);
}
