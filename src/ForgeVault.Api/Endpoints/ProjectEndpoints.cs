using System.Security.Claims;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Authorization;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

// docs/modules/01_FOUNDATION_AND_TENANCY.md. Thin CRUD; ProjectWrite RBAC added in M5
// (docs/architecture/IMPLEMENTATION_READINESS.md) — a RoleAssignment at Organization scope
// (or, once one exists, at the Project's own scope) is required to write. Creation is shared
// with MCP admin.project.create (TenancyProvisioning).
public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/organizations/{organizationId:guid}/projects",
            async (
                Guid organizationId,
                CreateProjectRequest request,
                ForgeVaultDbContext db,
                IPermissionChecker permissions,
                ClaimsPrincipal user,
                HttpContext http,
                CancellationToken ct) =>
            {
                var (project, error) = await TenancyProvisioning.CreateProjectAsync(
                    db, permissions, organizationId, request.Name, request.Slug, request.Description,
                    user.GetUserId(), user.GetActorType(), http.TraceIdentifier, ct);
                return error switch
                {
                    null => Results.Created($"/api/v1/projects/{project!.Id}", project),
                    "organization_not_found" => Results.NotFound(new ErrorResponse(error)),
                    "forbidden" => Results.Forbid(),
                    _ => Results.Conflict(new ErrorResponse(error)),
                };
            }).RequireAuthorization();

        app.MapGet("/api/v1/organizations/{organizationId:guid}/projects",
            async (Guid organizationId, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var identityId = user.GetUserId();
                if (await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct))
                {
                    var ownsOrg = await db.Organizations.AnyAsync(
                        o => o.Id == organizationId && o.CreatedBy == identityId, ct);
                    if (!ownsOrg)
                    {
                        return Results.Forbid();
                    }
                }

                var projects = await db.Projects
                    .Where(p => p.OrganizationId == organizationId)
                    .OrderBy(p => p.Name)
                    .ToListAsync(ct);

                return Results.Ok(projects.Select(ToResponse));
            }).RequireAuthorization();

        var byId = app.MapGroup("/api/v1/projects").RequireAuthorization();

        byId.MapGet("/{id:guid}", async (Guid id, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var project = await db.Projects.FindAsync([id], ct);
            if (project is null)
            {
                return Results.NotFound();
            }

            var identityId = user.GetUserId();
            if (await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct))
            {
                var ownsOrg = await db.Organizations.AnyAsync(
                    o => o.Id == project.OrganizationId && o.CreatedBy == identityId, ct);
                if (!ownsOrg)
                {
                    return Results.Forbid();
                }
            }

            return Results.Ok(ToResponse(project));
        });

        byId.MapPut("/{id:guid}", async (
            Guid id,
            UpdateProjectRequest request,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var project = await db.Projects.FindAsync([id], ct);
            if (project is null)
            {
                return Results.NotFound();
            }

            var scope = new ResourceScope(project.OrganizationId, project.Id, null);
            if (!await permissions.HasPermissionAsync(user.GetUserId(), Permission.ProjectWrite, scope, ct))
            {
                return Results.Forbid();
            }

            if (request.Name is not null)
            {
                project.Name = request.Name;
            }

            if (request.Slug is not null)
            {
                project.Slug = request.Slug;
            }

            if (request.Description is not null)
            {
                project.Description = request.Description;
            }

            if (request.Status is not null)
            {
                project.Status = request.Status.Value;
            }

            project.UpdatedAt = DateTimeOffset.UtcNow;
            db.AuditLogs.Add(AuditLogFactory.Create(
                user.GetUserId(), user.GetActorType(), "PROJECT_UPDATE", "project", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToResponse(project));
        });

        byId.MapDelete("/{id:guid}", async (
            Guid id,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var project = await db.Projects.FindAsync([id], ct);
            if (project is null)
            {
                return Results.NotFound();
            }

            var scope = new ResourceScope(project.OrganizationId, project.Id, null);
            if (!await permissions.HasPermissionAsync(user.GetUserId(), Permission.ProjectWrite, scope, ct))
            {
                return Results.Forbid();
            }

            if (await db.Environments.AnyAsync(e => e.ProjectId == id, ct))
            {
                return Results.Conflict(new ErrorResponse("project_has_environments"));
            }

            var now = DateTimeOffset.UtcNow;
            var actorId = user.GetUserId();
            var actorType = user.GetActorType();

            var activeAssignments = await db.RoleAssignments
                .Where(r => r.ScopeType == RoleScopeType.Project && r.ScopeId == id && r.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var assignment in activeAssignments)
            {
                assignment.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(
                    actorId, actorType, "ACCESS_REVOKED", "role_assignment", assignment.Id, http.TraceIdentifier));
            }

            db.Projects.Remove(project);
            db.AuditLogs.Add(AuditLogFactory.Create(
                actorId, actorType, "PROJECT_DELETE", "project", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        });
    }

    internal static ProjectResponse ToResponse(Project project) => new(
        project.Id,
        project.OrganizationId,
        project.Name,
        project.Slug,
        project.Description,
        project.Status.ToString(),
        project.CreatedAt,
        project.UpdatedAt);
}

public sealed record CreateProjectRequest(string Name, string Slug, string? Description);

public sealed record UpdateProjectRequest(string? Name, string? Slug, string? Description, ProjectStatus? Status);

public sealed record ProjectResponse(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string Slug,
    string? Description,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
