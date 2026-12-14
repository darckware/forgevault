using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Authorization;
using ForgeVault.Application.Security;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

// docs/modules/03_SECRETS_AND_ENCRYPTION.md and docs/modules/05_ACCESS_BROKER_AND_API.md.
// Core vertical slice of milestone M4, with RBAC + audit added in M5
// (docs/architecture/IMPLEMENTATION_READINESS.md). No endpoint except the value-reveal one
// below ever returns a decrypted value, and that one still requires SecretReadValue.
public static class SecretEndpoints
{
    public static void MapSecretEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/secrets").RequireAuthorization();

        group.MapPost("/", async (
            CreateSecretRequest request,
            ForgeVaultDbContext db,
            IEnvelopeEncryptionService crypto,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var environment = await db.Environments
                .Where(e => e.Id == request.EnvironmentId)
                .Select(e => new { e.Id, e.ProjectId, OrganizationId = e.Project!.OrganizationId })
                .SingleOrDefaultAsync(ct);

            if (environment is null)
            {
                return Results.NotFound(new ErrorResponse("environment_not_found"));
            }

            var actorId = user.GetUserId();
            var scope = new ResourceScope(environment.OrganizationId, environment.ProjectId, environment.Id);
            if (!await permissions.HasPermissionAsync(actorId, Permission.SecretWrite, scope, ct))
            {
                return Results.Forbid();
            }

            if (await db.Secrets.AnyAsync(s => s.EnvironmentId == request.EnvironmentId && s.Name == request.Name, ct))
            {
                return Results.Conflict(new ErrorResponse("secret_name_taken"));
            }

            var now = DateTimeOffset.UtcNow;
            var secret = new Secret
            {
                Id = Guid.NewGuid(),
                EnvironmentId = request.EnvironmentId,
                Name = request.Name,
                Type = request.Type,
                Provider = request.Provider,
                Description = request.Description,
                OwnerId = actorId,
                Status = SecretStatus.Active,
                CurrentVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
                ExpiresAt = request.ExpiresAt,
            };

            var payload = await crypto.EncryptAsync(Encoding.UTF8.GetBytes(request.Value), ct);
            var version = new SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = secret.Id,
                Version = 1,
                Ciphertext = payload.Ciphertext,
                EncryptedDek = payload.EncryptedDek,
                Nonce = payload.Nonce,
                AuthTag = payload.AuthTag,
                Algorithm = payload.Algorithm,
                CreatedBy = actorId,
                CreatedAt = now,
            };

            db.Secrets.Add(secret);
            db.SecretVersions.Add(version);
            db.AuditLogs.Add(AuditLogFactory.Create(actorId, user.GetActorType(), "SECRET_CREATE", "secret", secret.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/v1/secrets/{secret.Id}", SecretScopeResolver.ToMetadataResponse(secret));
        });

        group.MapGet("/", async (Guid? environmentId, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var identityId = user.GetUserId();
            var environments = await db.Environments
                .Where(e => environmentId == null || e.Id == environmentId)
                .Select(e => new { e.Id, e.ProjectId, OrganizationId = e.Project!.OrganizationId })
                .ToListAsync(ct);
            var readableEnvironmentIds = new List<Guid>();
            foreach (var environment in environments)
            {
                var scope = new ResourceScope(environment.OrganizationId, environment.ProjectId, environment.Id);
                if (await permissions.HasPermissionAsync(identityId, Permission.SecretWrite, scope, ct) ||
                    await permissions.HasPermissionAsync(identityId, Permission.SecretReadValue, scope, ct))
                {
                    readableEnvironmentIds.Add(environment.Id);
                }
            }

            var isAgentUser = await SecretAccessAuthorizer.IsAgentUserAsync(db, identityId, ct);
            var grantedSecretIds = await db.SecretAccessGrants
                .Where(g => g.IdentityId == identityId && g.RevokedAt == null)
                .Select(g => g.SecretId)
                .ToListAsync(ct);
            var query = db.Secrets.Where(s =>
                (readableEnvironmentIds.Contains(s.EnvironmentId) && (!isAgentUser || s.OwnerId == identityId)) ||
                grantedSecretIds.Contains(s.Id));
            if (environmentId is not null)
            {
                query = query.Where(s => s.EnvironmentId == environmentId);
            }

            var secrets = await query.OrderBy(s => s.Name).ToListAsync(ct);
            return Results.Ok(secrets.Select(SecretScopeResolver.ToMetadataResponse));
        });

        group.MapPut("/{id:guid}/restriction", async (
            Guid id, SetSecretRestrictionRequest request, ForgeVaultDbContext db,
            IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null) return Results.NotFound();
            var (secret, scope) = resolved.Value;
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, user.GetUserId(), secret, scope, ct))
                return Results.Forbid();
            await SecretRestriction.ChangeAsync(db, secret, request.Restricted, user.GetUserId(), user.GetActorType(), http.TraceIdentifier, ct);
            return Results.Ok(SecretScopeResolver.ToMetadataResponse(secret));
        });

        group.MapGet("/{id:guid}", async (Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            if (!await SecretAccessAuthorizer.CanReadMetadataAsync(db, permissions, user.GetUserId(), id, scope, ct))
            {
                return Results.Forbid();
            }

            db.AuditLogs.Add(AuditLogFactory.Create(user.GetUserId(), user.GetActorType(), "SECRET_READ", "secret", id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(SecretScopeResolver.ToMetadataResponse(secret));
        });

        // Updating the value always creates a new immutable SecretVersion — never an
        // in-place overwrite (docs/ForgeVault.md §22/§106; module 03 §4 invariant 1).
        group.MapPut("/{id:guid}", async (
            Guid id,
            UpdateSecretValueRequest request,
            ForgeVaultDbContext db,
            IEnvelopeEncryptionService crypto,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            var actorId = user.GetUserId();
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, actorId, secret, scope, ct))
            {
                return Results.Forbid();
            }

            if (secret.Status is SecretStatus.Revoked or SecretStatus.Archived)
            {
                return Results.Conflict(new ErrorResponse("secret_not_active"));
            }

            var now = DateTimeOffset.UtcNow;
            var newVersionNumber = secret.CurrentVersion + 1;

            var payload = await crypto.EncryptAsync(Encoding.UTF8.GetBytes(request.Value), ct);
            var version = new SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = secret.Id,
                Version = newVersionNumber,
                Ciphertext = payload.Ciphertext,
                EncryptedDek = payload.EncryptedDek,
                Nonce = payload.Nonce,
                AuthTag = payload.AuthTag,
                Algorithm = payload.Algorithm,
                CreatedBy = actorId,
                CreatedAt = now,
            };

            secret.CurrentVersion = newVersionNumber;
            secret.UpdatedAt = now;
            if (request.Description is not null)
            {
                secret.Description = request.Description;
            }

            if (request.ExpiresAt is not null)
            {
                secret.ExpiresAt = request.ExpiresAt;
            }

            db.SecretVersions.Add(version);
            db.AuditLogs.Add(AuditLogFactory.Create(actorId, user.GetActorType(), "SECRET_UPDATE", "secret", secret.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(SecretScopeResolver.ToMetadataResponse(secret));
        });

        group.MapGet("/{id:guid}/versions", async (Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            if (!await SecretAccessAuthorizer.CanReadMetadataAsync(db, permissions, user.GetUserId(), id, resolved.Value.Scope, ct))
            {
                return Results.Forbid();
            }

            var versions = await db.SecretVersions
                .Where(v => v.SecretId == id)
                .OrderByDescending(v => v.Version)
                .ToListAsync(ct);

            // Metadata only — never ciphertext/nonce/auth_tag/encrypted_dek (docs/ForgeVault.md §21).
            return Results.Ok(versions.Select(v => new SecretVersionResponse(v.Id, v.Version, v.Algorithm, v.CreatedBy, v.CreatedAt)));
        });

        // docs/modules/05_ACCESS_BROKER_AND_API.md. `mode` is part of the contract from day
        // one even though REVEAL is the only implemented value — BROKER/SESSION/LEASE/INJECT
        // become additive later without a breaking change (docs/ForgeVault.md §89).
        group.MapGet("/{id:guid}/value", async (
            Guid id,
            string? mode,
            ForgeVaultDbContext db,
            IEnvelopeEncryptionService crypto,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var accessMode = mode ?? "REVEAL";
            if (!string.Equals(accessMode, "REVEAL", StringComparison.Ordinal))
            {
                return Results.Json(new ErrorResponse("unsupported_access_mode"), statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            var actorId = user.GetUserId();
            var actorType = user.GetActorType();
            var requestId = http.TraceIdentifier;

            // Every attempt is audited — including denials (docs/modules/06_AUDIT_AND_GOVERNANCE.md
            // §4 invariant 3 and AC-05: a negation without an audit row is exactly the failure
            // mode this module exists to prevent). Access here is scope RBAC OR a narrower
            // per-secret SecretAccessGrant (see SecretAccessAuthorizer) — either is sufficient.
            if (!await SecretAccessAuthorizer.CanReadValueAsync(db, permissions, actorId, id, scope, ct))
            {
                db.AuditLogs.Add(AuditLogFactory.Create(
                    actorId, actorType, "FAILED_ACCESS", "secret", id, requestId, """{"reason":"forbidden"}"""));
                await db.SaveChangesAsync(ct);
                return Results.Forbid();
            }

            var isExpired = secret.ExpiresAt is not null && secret.ExpiresAt <= DateTimeOffset.UtcNow;
            if (secret.Status is not SecretStatus.Active || isExpired)
            {
                db.AuditLogs.Add(AuditLogFactory.Create(
                    actorId, actorType, "FAILED_ACCESS", "secret", id, requestId, """{"reason":"secret_not_active"}"""));
                await db.SaveChangesAsync(ct);
                return Results.Conflict(new ErrorResponse("secret_not_active"));
            }

            var currentVersion = await db.SecretVersions
                .Where(v => v.SecretId == id && v.Version == secret.CurrentVersion)
                .SingleAsync(ct);

            var payload = new EncryptedPayload(
                currentVersion.Ciphertext, currentVersion.EncryptedDek, currentVersion.Nonce, currentVersion.AuthTag, currentVersion.Algorithm);
            var plaintext = await crypto.DecryptAsync(payload, ct);
            var value = Encoding.UTF8.GetString(plaintext);

            db.AuditLogs.Add(AuditLogFactory.Create(actorId, actorType, "SECRET_REVEAL", "secret", id, requestId));
            await db.SaveChangesAsync(ct);

            var envelope = new CredentialEnvelope(
                RequestId: requestId,
                Identity: actorId.ToString(),
                Resource: secret.Id.ToString(),
                AccessMode: "REVEAL",
                ExpiresAt: secret.ExpiresAt,
                Credentials: new { value },
                Session: null,
                Broker: null,
                Lease: null,
                Metadata: new { });

            return Results.Ok(envelope);
        }).RequireAuthorization("RequireMfa");

        // docs/ForgeVault.md §104 (ROTATE != REVOKE) and §22/§106 (append-only versions).
        // Distinct from PUT above in intent/audit event (SECRET_ROTATE vs SECRET_UPDATE):
        // this is the deliberate "issue a new credential value" operation, not an edit to
        // metadata that happens to also change the value. Provider-driven auto-rotation
        // (PROVIDER_API type, §23) and cascade/impact-analysis on rotate remain module 07
        // (Fase 2) — this is the basic "create version N+1, N stays readable" operation
        // milestone M6 scopes in (docs/architecture/IMPLEMENTATION_READINESS.md §3).
        group.MapPost("/{id:guid}/rotate", async (
            Guid id,
            RotateSecretRequest request,
            ForgeVaultDbContext db,
            IEnvelopeEncryptionService crypto,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            var actorId = user.GetUserId();
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, actorId, secret, scope, ct))
            {
                return Results.Forbid();
            }

            if (secret.Status is SecretStatus.Revoked or SecretStatus.Archived)
            {
                return Results.Conflict(new ErrorResponse("secret_not_active"));
            }

            var now = DateTimeOffset.UtcNow;
            var newVersionNumber = secret.CurrentVersion + 1;

            var payload = await crypto.EncryptAsync(Encoding.UTF8.GetBytes(request.Value), ct);
            var version = new SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = secret.Id,
                Version = newVersionNumber,
                Ciphertext = payload.Ciphertext,
                EncryptedDek = payload.EncryptedDek,
                Nonce = payload.Nonce,
                AuthTag = payload.AuthTag,
                Algorithm = payload.Algorithm,
                CreatedBy = actorId,
                CreatedAt = now,
            };

            secret.CurrentVersion = newVersionNumber;
            secret.UpdatedAt = now;

            db.SecretVersions.Add(version);
            db.AuditLogs.Add(AuditLogFactory.Create(actorId, user.GetActorType(), "SECRET_ROTATE", "secret", secret.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(SecretScopeResolver.ToMetadataResponse(secret));
        });

        // M8 (docs/modules/09_FORGEHUB_FORGEROUTER_MCP_INTEGRATION.md, admin.secret.revoke),
        // cascade added in M14 (docs/modules/07_LIFECYCLE_ROTATION_REVOCATION.md §102
        // invariant 2 / UC-02 / AC-02): flips Status -> Revoked so no further
        // read/write/reveal/rotate succeeds, AND revokes every SecretAccessGrant and
        // McpServerAssignment binding that references this specific secret — the two
        // concrete "who consumes this credential" relationships that actually exist in this
        // codebase. Deliberately does NOT touch RoleAssignment: a scope-wide role isn't a
        // binding to this one secret, it's access to the whole Environment, and revoking a
        // secret must never silently take away someone's access to every other secret there
        // — see the decision note in IMPLEMENTATION_READINESS.md for the full boundary.
        // Provider-side revocation (§102 "revogar no provedor externo") stays out of scope —
        // no provider integration catalog exists (module 07 §2 "fora do escopo").
        group.MapPost("/{id:guid}/revoke", async (
            Guid id,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            var actorId = user.GetUserId();
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, actorId, secret, scope, ct))
            {
                return Results.Forbid();
            }

            if (secret.Status is SecretStatus.Revoked)
            {
                // Idempotent — revoking an already-revoked secret is not an error, and does
                // not re-run the cascade (already-revoked grants/assignments stay as they are).
                return Results.Ok(ToRevokeResponse(secret, 0, 0));
            }

            var now = DateTimeOffset.UtcNow;
            secret.Status = SecretStatus.Revoked;
            secret.UpdatedAt = now;

            var revokedGrants = await db.SecretAccessGrants
                .Where(g => g.SecretId == id && g.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var grant in revokedGrants)
            {
                grant.RevokedAt = now;
            }

            var revokedAssignments = await RevokeMcpAssignmentsReferencingSecretAsync(db, id, now, ct);

            db.AuditLogs.Add(AuditLogFactory.Create(
                actorId, user.GetActorType(), "SECRET_REVOKE", "secret", secret.Id, http.TraceIdentifier,
                $$"""{"revokedAccessGrants":{{revokedGrants.Count}},"revokedMcpAssignments":{{revokedAssignments}}}"""));
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToRevokeResponse(secret, revokedGrants.Count, revokedAssignments));
        });

        group.MapDelete("/{id:guid}", async (
            Guid id,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound(new ErrorResponse("secret_not_found"));
            }

            var (secret, scope) = resolved.Value;
            var actorId = user.GetUserId();
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, actorId, secret, scope, ct))
            {
                return Results.Forbid();
            }

            var now = DateTimeOffset.UtcNow;
            var revokedAssignments = await RevokeMcpAssignmentsReferencingSecretAsync(db, id, now, ct);

            db.AuditLogs.Add(AuditLogFactory.Create(
                actorId,
                user.GetActorType(),
                "SECRET_DELETE",
                "secret",
                secret.Id,
                http.TraceIdentifier,
                AuditMetadata.Build([
                    ("secretName", secret.Name),
                    ("previousStatus", secret.Status.ToString()),
                    ("revokedMcpAssignments", revokedAssignments.ToString()),
                ])));

            var versions = await db.SecretVersions.Where(v => v.SecretId == id).ToListAsync(ct);
            var grants = await db.SecretAccessGrants.Where(g => g.SecretId == id).ToListAsync(ct);
            db.SecretVersions.RemoveRange(versions);
            db.SecretAccessGrants.RemoveRange(grants);
            db.Secrets.Remove(secret);
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        });

        // docs/modules/07_LIFECYCLE_ROTATION_REVOCATION.md §108/§109 (dependency mapping /
        // impact analysis) — "who would be affected by revoking or rotating this secret",
        // surfaced before the destructive action rather than only recorded in the audit log
        // afterwards. Same SecretWrite gate as rotate/revoke themselves: this is information
        // for whoever is about to perform one of those, not a general-purpose read endpoint.
        group.MapGet("/{id:guid}/impact", async (
            Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var resolved = await SecretScopeResolver.ResolveWithScopeAsync(db, id, ct);
            if (resolved is null)
            {
                return Results.NotFound();
            }

            var (secret, scope) = resolved.Value;
            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, user.GetUserId(), secret, scope, ct))
            {
                return Results.Forbid();
            }

            var roleConsumers = await permissions.ListIdentitiesWithPermissionAsync(Permission.SecretReadValue, scope, ct);
            var accessGrantIdentityIds = await db.SecretAccessGrants
                .Where(g => g.SecretId == id && g.RevokedAt == null)
                .Select(g => g.IdentityId)
                .ToListAsync(ct);
            var mcpAssignmentIds = await FindMcpAssignmentIdsReferencingSecretAsync(db, id, ct);

            return Results.Ok(new SecretImpactResponse(
                id,
                roleConsumers.Select(r => new RoleConsumer(r.IdentityId, r.Role)).ToList(),
                accessGrantIdentityIds,
                mcpAssignmentIds));
        });
    }

    internal static SecretRevokeResponse ToRevokeResponse(Secret secret, int revokedAccessGrants, int revokedMcpAssignments) => new(
        secret.Id, secret.EnvironmentId, secret.Name, secret.Type.ToString(), secret.Provider, secret.Description,
        secret.Status.ToString(), secret.CurrentVersion, secret.CreatedAt, secret.UpdatedAt, secret.ExpiresAt,
        revokedAccessGrants, revokedMcpAssignments);

    // Shared by revoke (mutates) and impact analysis (read-only) — both need "which
    // McpServerAssignment rows reference this secret", found by parsing each active
    // assignment's ParamValuesJson for a {"secretId": "<this id>"} entry, same shape
    // McpAssignmentRenderer already resolves at render time.
    internal static bool AssignmentReferencesSecret(string paramValuesJson, Guid secretId)
    {
        using var doc = JsonDocument.Parse(paramValuesJson);
        return doc.RootElement.EnumerateObject().Any(property =>
            property.Value.ValueKind == JsonValueKind.Object &&
            property.Value.TryGetProperty("secretId", out var secretIdElement) &&
            secretIdElement.ValueKind == JsonValueKind.String &&
            Guid.TryParse(secretIdElement.GetString(), out var referenced) &&
            referenced == secretId);
    }

    internal static async Task<int> RevokeMcpAssignmentsReferencingSecretAsync(ForgeVaultDbContext db, Guid secretId, DateTimeOffset now, CancellationToken ct)
    {
        var activeAssignments = await db.McpServerAssignments.Where(a => a.RevokedAt == null).ToListAsync(ct);
        var count = 0;
        foreach (var assignment in activeAssignments)
        {
            if (AssignmentReferencesSecret(assignment.ParamValuesJson, secretId))
            {
                assignment.RevokedAt = now;
                count++;
            }
        }

        return count;
    }

    internal static async Task<List<Guid>> FindMcpAssignmentIdsReferencingSecretAsync(ForgeVaultDbContext db, Guid secretId, CancellationToken ct)
    {
        var activeAssignments = await db.McpServerAssignments
            .Where(a => a.RevokedAt == null)
            .Select(a => new { a.Id, a.ParamValuesJson })
            .ToListAsync(ct);

        return activeAssignments
            .Where(a => AssignmentReferencesSecret(a.ParamValuesJson, secretId))
            .Select(a => a.Id)
            .ToList();
    }
}

public sealed record CreateSecretRequest(
    Guid EnvironmentId,
    string Name,
    SecretType Type,
    string? Provider,
    string? Description,
    string Value,
    DateTimeOffset? ExpiresAt);

public sealed record UpdateSecretValueRequest(string Value, string? Description, DateTimeOffset? ExpiresAt);

public sealed record RotateSecretRequest(string Value);

public sealed record SecretResponse(
    Guid Id,
    Guid EnvironmentId,
    string Name,
    string Type,
    string? Provider,
    string? Description,
    string Status,
    int CurrentVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    bool Restricted = false);

public sealed record SetSecretRestrictionRequest(bool Restricted);

public sealed record SecretVersionResponse(Guid Id, int Version, string Algorithm, Guid CreatedBy, DateTimeOffset CreatedAt);

// Superset of SecretResponse's fields (structurally compatible with any caller that only
// knows about SecretResponse) plus the two cascade counts from module 07's revoke.
public sealed record SecretRevokeResponse(
    Guid Id,
    Guid EnvironmentId,
    string Name,
    string Type,
    string? Provider,
    string? Description,
    string Status,
    int CurrentVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    int RevokedAccessGrants,
    int RevokedMcpAssignments);

public sealed record RoleConsumer(Guid IdentityId, string Role);

public sealed record SecretImpactResponse(
    Guid SecretId,
    List<RoleConsumer> RoleAssignmentConsumers,
    List<Guid> AccessGrantIdentityIds,
    List<Guid> McpAssignmentIds);

// docs/ForgeVault.md §84 — standardized envelope; `Credentials` is only populated for
// AccessMode == "REVEAL" (the only mode implemented as of M5).
public sealed record CredentialEnvelope(
    string RequestId,
    string Identity,
    string Resource,
    string AccessMode,
    DateTimeOffset? ExpiresAt,
    object? Credentials,
    object? Session,
    object? Broker,
    object? Lease,
    object Metadata);
