using System.Security.Claims;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Authorization;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
// See docs/modules/01_FOUNDATION_AND_TENANCY.md — alias avoids CS0104 against System.Environment.
using Environment = ForgeVault.Domain.Entities.Environment;

namespace ForgeVault.Api.Endpoints;

// docs/modules/01_FOUNDATION_AND_TENANCY.md. Thin CRUD with EnvironmentWrite RBAC
// (docs/architecture/IMPLEMENTATION_READINESS.md).
public static class EnvironmentEndpoints
{
    public static void MapEnvironmentEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/projects/{projectId:guid}/environments",
            async (
                Guid projectId,
                CreateEnvironmentRequest request,
                ForgeVaultDbContext db,
                IPermissionChecker permissions,
                ClaimsPrincipal user,
                HttpContext http,
                CancellationToken ct) =>
            {
                var (environment, error) = await TenancyProvisioning.CreateEnvironmentAsync(
                    db, permissions, projectId, request.Name, request.Slug,
                    user.GetUserId(), user.GetActorType(), http.TraceIdentifier, ct);
                return error switch
                {
                    null => Results.Created($"/api/v1/environments/{environment!.Id}", environment),
                    "project_not_found" => Results.NotFound(new ErrorResponse(error)),
                    "forbidden" => Results.Forbid(),
                    _ => Results.Conflict(new ErrorResponse(error)),
                };
            }).RequireAuthorization();

        app.MapGet("/api/v1/projects/{projectId:guid}/environments",
            async (Guid projectId, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var identityId = user.GetUserId();
                if (await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct))
                {
                    var ownsOrg = await db.Projects.AnyAsync(
                        p => p.Id == projectId && p.Organization!.CreatedBy == identityId, ct);
                    if (!ownsOrg)
                    {
                        return Results.Forbid();
                    }
                }

                var environments = await db.Environments
                    .Where(e => e.ProjectId == projectId)
                    .OrderBy(e => e.Name)
                    .ToListAsync(ct);

                return Results.Ok(environments.Select(ToResponse));
            }).RequireAuthorization();

        var byId = app.MapGroup("/api/v1/environments").RequireAuthorization();

        byId.MapGet("/{id:guid}", async (Guid id, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var environment = await db.Environments.FindAsync([id], ct);
            if (environment is null)
            {
                return Results.NotFound();
            }

            var identityId = user.GetUserId();
            if (await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct))
            {
                var ownsOrg = await db.Projects.AnyAsync(
                    p => p.Id == environment.ProjectId && p.Organization!.CreatedBy == identityId, ct);
                if (!ownsOrg)
                {
                    return Results.Forbid();
                }
            }

            return Results.Ok(ToResponse(environment));
        });

        byId.MapPut("/{id:guid}", async (
            Guid id,
            UpdateEnvironmentRequest request,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var environment = await db.Environments
                .Where(e => e.Id == id)
                .Select(e => new { Entity = e, e.ProjectId, OrganizationId = e.Project!.OrganizationId })
                .SingleOrDefaultAsync(ct);

            if (environment is null)
            {
                return Results.NotFound();
            }

            var scope = new ResourceScope(environment.OrganizationId, environment.ProjectId, id);
            if (!await permissions.HasPermissionAsync(user.GetUserId(), Permission.EnvironmentWrite, scope, ct))
            {
                return Results.Forbid();
            }

            if (request.Name is not null && request.Name.Value != environment.Entity.Name)
            {
                var nameTaken = await db.Environments.AnyAsync(
                    e => e.ProjectId == environment.ProjectId && e.Id != id && e.Name == request.Name.Value,
                    ct);
                if (nameTaken)
                {
                    return Results.Conflict(new ErrorResponse("environment_name_taken"));
                }

                environment.Entity.Name = request.Name.Value;
            }

            if (request.Slug is not null)
            {
                var trimmedSlug = request.Slug.Trim();
                if (trimmedSlug.Length == 0)
                {
                    return Results.BadRequest(new ErrorResponse("invalid_slug"));
                }

                if (!string.Equals(trimmedSlug, environment.Entity.Slug, StringComparison.Ordinal))
                {
                    var slugTaken = await db.Environments.AnyAsync(
                        e => e.ProjectId == environment.ProjectId && e.Id != id && e.Slug == trimmedSlug,
                        ct);
                    if (slugTaken)
                    {
                        return Results.Conflict(new ErrorResponse("environment_slug_taken"));
                    }

                    environment.Entity.Slug = trimmedSlug;
                }
            }

            db.AuditLogs.Add(AuditLogFactory.Create(
                user.GetUserId(), user.GetActorType(), "ENVIRONMENT_UPDATE", "environment", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToResponse(environment.Entity));
        });

        byId.MapDelete("/{id:guid}", async (
            Guid id,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var environment = await db.Environments
                .Where(e => e.Id == id)
                .Select(e => new { Entity = e, e.ProjectId, OrganizationId = e.Project!.OrganizationId })
                .SingleOrDefaultAsync(ct);

            if (environment is null)
            {
                return Results.NotFound();
            }

            var scope = new ResourceScope(environment.OrganizationId, environment.ProjectId, id);
            if (!await permissions.HasPermissionAsync(user.GetUserId(), Permission.EnvironmentWrite, scope, ct))
            {
                return Results.Forbid();
            }

            if (await db.Secrets.AnyAsync(s => s.EnvironmentId == id, ct))
            {
                return Results.Conflict(new ErrorResponse("environment_has_secrets"));
            }

            var now = DateTimeOffset.UtcNow;
            var actorId = user.GetUserId();
            var actorType = user.GetActorType();

            var activeAssignments = await db.RoleAssignments
                .Where(r => r.ScopeType == RoleScopeType.Environment && r.ScopeId == id && r.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var assignment in activeAssignments)
            {
                assignment.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(
                    actorId, actorType, "ACCESS_REVOKED", "role_assignment", assignment.Id, http.TraceIdentifier));
            }

            db.Environments.Remove(environment.Entity);
            db.AuditLogs.Add(AuditLogFactory.Create(
                actorId, actorType, "ENVIRONMENT_DELETE", "environment", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        });
    }

    internal static EnvironmentResponse ToResponse(Environment environment) => new(
        environment.Id,
        environment.ProjectId,
        environment.Name.ToString(),
        environment.Slug,
        environment.CreatedAt);
}

public sealed record CreateEnvironmentRequest(EnvironmentKind Name, string Slug);

public sealed record UpdateEnvironmentRequest(EnvironmentKind? Name, string? Slug);

public sealed record EnvironmentResponse(Guid Id, Guid ProjectId, string Name, string Slug, DateTimeOffset CreatedAt);
