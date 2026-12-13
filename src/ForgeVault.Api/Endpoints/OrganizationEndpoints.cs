using System.Security.Claims;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Authorization;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

// docs/modules/01_FOUNDATION_AND_TENANCY.md. Thin CRUD for milestone M4/M5
// (docs/architecture/IMPLEMENTATION_READINESS.md). Organization creation deliberately has
// no RBAC scoping beyond authentication: it is the root of the hierarchy, so there is no
// parent scope to inherit a role from — gating it properly belongs to module 01's actual
// bootstrap flow (docs/ForgeVault.md §141), not yet implemented as code. Every other
// resource (Project/Environment/Secret) inherits RBAC from the Organization/Project scope
// once a role is assigned there.
public static class OrganizationEndpoints
{
    public static void MapOrganizationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/organizations").RequireAuthorization();

        group.MapPost("/", async (CreateOrganizationRequest request, ForgeVaultDbContext db, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            if (await db.Organizations.AnyAsync(o => o.Name == request.Name, ct))
            {
                return Results.Conflict(new ErrorResponse("organization_name_taken"));
            }

            var now = DateTimeOffset.UtcNow;
            var creatorId = user.GetUserId();
            var actorType = user.GetActorType();
            var organization = new Organization
            {
                Id = Guid.NewGuid(),
                Name = request.Name,
                Slug = request.Slug,
                Status = OrganizationStatus.Active,
                CreatedBy = creatorId,
                CreatedAt = now,
                UpdatedAt = now,
            };

            db.Organizations.Add(organization);
            db.AuditLogs.Add(AuditLogFactory.Create(
                creatorId, actorType, "ORGANIZATION_CREATE", "organization", organization.Id, http.TraceIdentifier));

            // Grant Owner on the new organization only when the caller already holds Owner/Admin
            // at Organization scope — prevents unprivileged identities or Project/Environment-scoped
            // admins from creating a throwaway org to acquire org-level Role.Owner.
            // Agent login users (UserAccessProfile.Agent) instead receive Role.ProjectAdmin on the
            // organization they created so they can provision Projects, Environments, and their own
            // Secrets without gaining UserManage, RoleAssignmentWrite, AuditRead, or McpRegistryWrite.
            var hasOrgAdmin = await db.RoleAssignments.AnyAsync(
                r => r.IdentityId == creatorId
                    && r.RevokedAt == null
                    && r.ScopeType == RoleScopeType.Organization
                    && (r.Role == Role.Owner || r.Role == Role.Admin),
                ct);
            if (hasOrgAdmin)
            {
                var ownerAssignment = new RoleAssignment
                {
                    Id = Guid.NewGuid(),
                    IdentityId = creatorId,
                    Role = Role.Owner,
                    ScopeType = RoleScopeType.Organization,
                    ScopeId = organization.Id,
                    CreatedAt = now,
                };
                db.RoleAssignments.Add(ownerAssignment);
                db.AuditLogs.Add(AuditLogFactory.Create(
                    creatorId, actorType, "ACCESS_GRANTED", "role_assignment", ownerAssignment.Id, http.TraceIdentifier));
            }
            else if (await SecretAccessAuthorizer.IsAgentUserAsync(db, creatorId, ct))
            {
                var agentOrgAssignment = new RoleAssignment
                {
                    Id = Guid.NewGuid(),
                    IdentityId = creatorId,
                    Role = Role.ProjectAdmin,
                    ScopeType = RoleScopeType.Organization,
                    ScopeId = organization.Id,
                    CreatedAt = now,
                };
                db.RoleAssignments.Add(agentOrgAssignment);
                db.AuditLogs.Add(AuditLogFactory.Create(
                    creatorId, actorType, "ACCESS_GRANTED", "role_assignment", agentOrgAssignment.Id, http.TraceIdentifier));
            }

            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/v1/organizations/{organization.Id}", ToResponse(organization));
        });

        group.MapGet("/", async (ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var identityId = user.GetUserId();
            var isAgentUser = await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct);
            var query = db.Organizations.AsQueryable();
            if (isAgentUser)
            {
                query = query.Where(o => o.CreatedBy == identityId);
            }

            var organizations = await query.OrderBy(o => o.Name).ToListAsync(ct);
            return Results.Ok(organizations.Select(ToResponse));
        });

        group.MapGet("/{id:guid}", async (Guid id, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var organization = await db.Organizations.FindAsync([id], ct);
            if (organization is null)
            {
                return Results.NotFound();
            }

            var identityId = user.GetUserId();
            if (await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct) && organization.CreatedBy != identityId)
            {
                return Results.Forbid();
            }

            return Results.Ok(ToResponse(organization));
        });

        group.MapPut("/{id:guid}", async (Guid id, UpdateOrganizationRequest request, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var organization = await db.Organizations.FindAsync([id], ct);
            if (organization is null)
            {
                return Results.NotFound();
            }

            var actorId = user.GetUserId();
            var canManageOrg =
                await permissions.HasPermissionAsync(actorId, Permission.UserManage, new ResourceScope(id, null, null), ct) ||
                (await SecretAccessAuthorizer.IsAgentUserAsync(db, actorId, ct) && organization.CreatedBy == actorId) ||
                (organization.CreatedBy is { } createdById &&
                 await SecretAccessAuthorizer.IsAgentUserAsync(db, createdById, ct) &&
                 await db.RoleAssignments.AnyAsync(
                     r => r.IdentityId == actorId && r.RevokedAt == null &&
                          r.ScopeType == RoleScopeType.Organization &&
                          (r.Role == Role.Owner || r.Role == Role.Admin), ct));
            if (!canManageOrg)
            {
                return Results.Forbid();
            }

            if (request.Name is not null)
            {
                organization.Name = request.Name;
            }

            if (request.Slug is not null)
            {
                organization.Slug = request.Slug;
            }

            if (request.Status is not null)
            {
                organization.Status = request.Status.Value;
            }

            organization.UpdatedAt = DateTimeOffset.UtcNow;
            db.AuditLogs.Add(AuditLogFactory.Create(user.GetUserId(), user.GetActorType(), "ORGANIZATION_UPDATE", "organization", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToResponse(organization));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var organization = await db.Organizations.FindAsync([id], ct);
            if (organization is null)
            {
                return Results.NotFound();
            }

            var actorId = user.GetUserId();
            var canDeleteOrg =
                await permissions.HasPermissionAsync(actorId, Permission.UserManage, new ResourceScope(id, null, null), ct) ||
                (await SecretAccessAuthorizer.IsAgentUserAsync(db, actorId, ct) && organization.CreatedBy == actorId) ||
                (organization.CreatedBy is { } createdById &&
                 await SecretAccessAuthorizer.IsAgentUserAsync(db, createdById, ct) &&
                 await db.RoleAssignments.AnyAsync(
                     r => r.IdentityId == actorId && r.RevokedAt == null &&
                          r.ScopeType == RoleScopeType.Organization &&
                          (r.Role == Role.Owner || r.Role == Role.Admin), ct));
            if (!canDeleteOrg)
            {
                return Results.Forbid();
            }

            // docs/modules/01_FOUNDATION_AND_TENANCY.md §4 invariant 1.
            if (await db.Projects.AnyAsync(p => p.OrganizationId == id, ct))
            {
                return Results.Conflict(new ErrorResponse("organization_has_projects"));
            }

            var now = DateTimeOffset.UtcNow;
            var actorType = user.GetActorType();

            // Revoke all active role assignments scoped to this organization so deleted
            // orgs never leave dangling Role.Owner/Admin rows satisfying HasPermissionAnywhereAsync.
            var activeAssignments = await db.RoleAssignments
                .Where(r => r.ScopeType == RoleScopeType.Organization && r.ScopeId == id && r.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var assignment in activeAssignments)
            {
                assignment.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(
                    actorId, actorType, "ACCESS_REVOKED", "role_assignment", assignment.Id, http.TraceIdentifier));
            }

            db.Organizations.Remove(organization);
            db.AuditLogs.Add(AuditLogFactory.Create(actorId, actorType, "ORGANIZATION_DELETE", "organization", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        });
    }

    private static OrganizationResponse ToResponse(Organization organization) => new(
        organization.Id,
        organization.Name,
        organization.Slug,
        organization.Status.ToString(),
        organization.CreatedAt,
        organization.UpdatedAt);
}

public sealed record CreateOrganizationRequest(string Name, string Slug);

public sealed record UpdateOrganizationRequest(string? Name, string? Slug, OrganizationStatus? Status);

public sealed record OrganizationResponse(
    Guid Id,
    string Name,
    string Slug,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
