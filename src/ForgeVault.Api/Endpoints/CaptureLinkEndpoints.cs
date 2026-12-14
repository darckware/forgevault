using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Authorization;
using ForgeVault.Application.Security;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

public static class CaptureLinkTokenFactory
{
    public const string Prefix = "fv_cap_";

    public static string GenerateRawToken()
    {
        var random = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return $"{Prefix}{random}";
    }

    public static bool IsPlausibleToken(string? rawToken) =>
        !string.IsNullOrWhiteSpace(rawToken) &&
        rawToken.StartsWith(Prefix, StringComparison.Ordinal) &&
        rawToken.Length is >= 40 and <= 96;

    public static string Hash(string rawToken) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}

public static class CaptureLinkService
{
    public const int DefaultTtlSeconds = 300;
    public const int MinTtlSeconds = 60;
    public const int MaxTtlSeconds = 900;
    public const int MaxSecretValueBytes = 65_536;

    public static async Task<(CreateCaptureLinkResult? Result, string? ErrorCode, int StatusCode)> CreateAsync(
        Guid environmentId,
        string secretName,
        SecretType secretType,
        string? provider,
        string? description,
        bool allowRotate,
        int? ttlSeconds,
        ForgeVaultDbContext db,
        IPermissionChecker permissions,
        IConfiguration configuration,
        ClaimsPrincipal user,
        string requestId,
        CancellationToken ct)
    {
        var trimmedName = secretName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName) || trimmedName.Length > 200)
        {
            return (null, "invalid_secret_name", StatusCodes.Status400BadRequest);
        }

        var trimmedProvider = string.IsNullOrWhiteSpace(provider) ? null : provider.Trim();
        if (trimmedProvider is not null && trimmedProvider.Length > 100)
        {
            return (null, "invalid_provider", StatusCodes.Status400BadRequest);
        }

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is not null && trimmedDescription.Length > 1000)
        {
            return (null, "invalid_description", StatusCodes.Status400BadRequest);
        }

        var ttl = ttlSeconds ?? DefaultTtlSeconds;
        if (ttl is < MinTtlSeconds or > MaxTtlSeconds)
        {
            return (null, "invalid_ttl_seconds", StatusCodes.Status400BadRequest);
        }

        var environment = await db.Environments
            .Where(e => e.Id == environmentId)
            .Select(e => new
            {
                e.Id,
                e.ProjectId,
                OrganizationId = e.Project!.OrganizationId,
                EnvironmentName = e.Name.ToString(),
                ProjectName = e.Project.Name,
                OrganizationName = e.Project.Organization!.Name,
            })
            .SingleOrDefaultAsync(ct);

        if (environment is null)
        {
            return (null, "environment_not_found", StatusCodes.Status404NotFound);
        }

        var actorId = user.GetUserId();
        var actorType = user.GetActorType();
        var scope = new ResourceScope(environment.OrganizationId, environment.ProjectId, environment.Id);
        if (!await permissions.HasPermissionAsync(actorId, Permission.SecretWrite, scope, ct))
        {
            return (null, "forbidden", StatusCodes.Status403Forbidden);
        }

        var existingSecret = await db.Secrets
            .SingleOrDefaultAsync(s => s.EnvironmentId == environmentId && s.Name == trimmedName, ct);
        if (existingSecret is not null)
        {
            if (!allowRotate)
            {
                return (null, "secret_name_taken", StatusCodes.Status409Conflict);
            }

            if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, actorId, existingSecret, scope, ct))
            {
                return (null, "forbidden", StatusCodes.Status403Forbidden);
            }

            if (existingSecret.Status is SecretStatus.Revoked or SecretStatus.Archived)
            {
                return (null, "secret_not_active", StatusCodes.Status409Conflict);
            }
        }

        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.AddSeconds(ttl);
        var rawToken = CaptureLinkTokenFactory.GenerateRawToken();
        var link = new SecretCaptureLink
        {
            Id = Guid.NewGuid(),
            TokenHash = CaptureLinkTokenFactory.Hash(rawToken),
            EnvironmentId = environmentId,
            SecretName = trimmedName,
            SecretType = secretType,
            Provider = trimmedProvider,
            Description = trimmedDescription,
            AllowRotate = allowRotate,
            CreatedByIdentityId = actorId,
            CreatedByActorType = actorType.ToString(),
            CreatedAt = now,
            ExpiresAt = expiresAt,
        };

        db.SecretCaptureLinks.Add(link);
        db.AuditLogs.Add(AuditLogFactory.Create(
            actorId,
            actorType,
            "CAPTURE_LINK_CREATED",
            "secret_capture_link",
            link.Id,
            requestId,
            AuditMetadata.Build([
                ("environmentId", environmentId.ToString()),
                ("secretName", trimmedName),
                ("secretType", secretType.ToString()),
                ("allowRotate", allowRotate ? "true" : "false"),
                ("expiresAt", expiresAt.ToString("O")),
            ])));
        await db.SaveChangesAsync(ct);

        var publicBaseUrl = (configuration["PublicBaseUrl"] ?? "https://forgevault.darckware.net").TrimEnd('/');
        var captureUrl = $"{publicBaseUrl}/capture/{rawToken}";

        return (new CreateCaptureLinkResult(
            link.Id,
            captureUrl,
            environment.OrganizationName,
            environment.ProjectName,
            environment.EnvironmentName,
            link.EnvironmentId,
            link.SecretName,
            link.SecretType.ToString(),
            link.AllowRotate,
            link.ExpiresAt), null, StatusCodes.Status201Created);
    }

    public static async Task<(CaptureLinkStatusResult? Result, string? ErrorCode, int StatusCode)> GetStatusAsync(
        Guid captureId,
        ForgeVaultDbContext db,
        IPermissionChecker permissions,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var link = await db.SecretCaptureLinks
            .Where(l => l.Id == captureId)
            .Select(l => new
            {
                l.Id,
                l.EnvironmentId,
                l.SecretName,
                l.SecretType,
                l.CreatedByIdentityId,
                l.ExpiresAt,
                l.UsedAt,
                l.CreatedSecretId,
                ProjectId = l.Environment!.ProjectId,
                OrganizationId = l.Environment.Project!.OrganizationId,
            })
            .SingleOrDefaultAsync(ct);

        if (link is null)
        {
            return (null, "capture_link_not_found", StatusCodes.Status404NotFound);
        }

        var actorId = user.GetUserId();
        var scope = new ResourceScope(link.OrganizationId, link.ProjectId, link.EnvironmentId);
        if (link.CreatedByIdentityId != actorId &&
            !await permissions.HasPermissionAsync(actorId, Permission.SecretWrite, scope, ct))
        {
            return (null, "forbidden", StatusCodes.Status403Forbidden);
        }

        var status = link.UsedAt is not null
            ? "completed"
            : link.ExpiresAt <= DateTimeOffset.UtcNow
                ? "expired"
                : "pending";

        return (new CaptureLinkStatusResult(
            link.Id,
            status,
            link.CreatedSecretId,
            link.EnvironmentId,
            link.SecretName,
            link.SecretType.ToString(),
            link.ExpiresAt,
            link.UsedAt), null, StatusCodes.Status200OK);
    }
}

public static class CaptureLinkEndpoints
{
    public static void MapCaptureLinkEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/capture-links");

        group.MapPost("/", async (
            CreateCaptureLinkRequest request,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            IConfiguration configuration,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (result, errorCode, statusCode) = await CaptureLinkService.CreateAsync(
                request.EnvironmentId,
                request.SecretName,
                request.SecretType,
                request.Provider,
                request.Description,
                request.AllowRotate,
                request.TtlSeconds,
                db,
                permissions,
                configuration,
                user,
                http.TraceIdentifier,
                ct);

            if (result is null)
            {
                return statusCode switch
                {
                    StatusCodes.Status400BadRequest => Results.BadRequest(new ErrorResponse(errorCode!)),
                    StatusCodes.Status403Forbidden => Results.Forbid(),
                    StatusCodes.Status404NotFound => Results.NotFound(new ErrorResponse(errorCode!)),
                    StatusCodes.Status409Conflict => Results.Conflict(new ErrorResponse(errorCode!)),
                    _ => Results.Problem(statusCode: statusCode),
                };
            }

            SetNoStoreHeaders(http);
            return Results.Created($"/api/v1/capture-links/{result.CaptureId}/status", result);
        }).RequireAuthorization();

        group.MapGet("/{id:guid}/status", async (
            Guid id,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (result, errorCode, statusCode) = await CaptureLinkService.GetStatusAsync(id, db, permissions, user, ct);
            if (result is null)
            {
                return statusCode switch
                {
                    StatusCodes.Status403Forbidden => Results.Forbid(),
                    StatusCodes.Status404NotFound => Results.NotFound(new ErrorResponse(errorCode!)),
                    _ => Results.Problem(statusCode: statusCode),
                };
            }

            SetNoStoreHeaders(http);
            return Results.Ok(result);
        }).RequireAuthorization();

        // Public one-time capture metadata — bearer is the 256-bit one-time token itself.
        group.MapGet("/{token}", async (
            string token,
            ForgeVaultDbContext db,
            HttpContext http,
            CancellationToken ct) =>
        {
            SetNoStoreHeaders(http);

            if (!CaptureLinkTokenFactory.IsPlausibleToken(token))
            {
                return Results.NotFound(new ErrorResponse("capture_link_not_found"));
            }

            var hash = CaptureLinkTokenFactory.Hash(token);
            var link = await db.SecretCaptureLinks
                .Where(l => l.TokenHash == hash)
                .Select(l => new
                {
                    l.SecretName,
                    l.SecretType,
                    l.Description,
                    l.AllowRotate,
                    l.ExpiresAt,
                    l.UsedAt,
                    EnvironmentName = l.Environment!.Name.ToString(),
                    ProjectName = l.Environment.Project!.Name,
                    OrganizationName = l.Environment.Project.Organization!.Name,
                })
                .SingleOrDefaultAsync(ct);

            if (link is null)
            {
                return Results.NotFound(new ErrorResponse("capture_link_not_found"));
            }

            if (link.UsedAt is not null)
            {
                return Results.Json(new ErrorResponse("capture_link_used"), statusCode: StatusCodes.Status410Gone);
            }

            if (link.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                return Results.Json(new ErrorResponse("capture_link_expired"), statusCode: StatusCodes.Status410Gone);
            }

            return Results.Ok(new PublicCaptureLinkMetadataResponse(
                link.OrganizationName,
                link.ProjectName,
                link.EnvironmentName,
                link.SecretName,
                link.SecretType.ToString(),
                link.Description,
                link.AllowRotate,
                link.ExpiresAt));
        }).AllowAnonymous().RequireRateLimiting("auth");

        // Public one-time secret submission — atomically consumes the token, encrypts and stores
        // the value directly in ForgeVault, records audit without the value, and returns ONLY
        // the resulting secretId (never echoing the submitted value).
        group.MapPost("/{token}/submit", async (
            string token,
            SubmitCaptureLinkRequest request,
            ForgeVaultDbContext db,
            IEnvelopeEncryptionService crypto,
            IPermissionChecker permissions,
            HttpContext http,
            CancellationToken ct) =>
        {
            SetNoStoreHeaders(http);

            if (!CaptureLinkTokenFactory.IsPlausibleToken(token))
            {
                return Results.NotFound(new ErrorResponse("capture_link_not_found"));
            }

            if (string.IsNullOrWhiteSpace(request.Value))
            {
                return Results.BadRequest(new ErrorResponse("secret_value_required"));
            }

            if (Encoding.UTF8.GetByteCount(request.Value) > CaptureLinkService.MaxSecretValueBytes)
            {
                return Results.BadRequest(new ErrorResponse("secret_value_too_large"));
            }

            var hash = CaptureLinkTokenFactory.Hash(token);
            var now = DateTimeOffset.UtcNow;

            var link = await db.SecretCaptureLinks
                .Include(l => l.Environment!)
                .ThenInclude(e => e.Project!)
                .SingleOrDefaultAsync(l => l.TokenHash == hash, ct);
            if (link is null)
            {
                return Results.NotFound(new ErrorResponse("capture_link_not_found"));
            }

            if (link.UsedAt is not null)
            {
                return Results.Json(new ErrorResponse("capture_link_used"), statusCode: StatusCodes.Status410Gone);
            }

            if (link.ExpiresAt <= now)
            {
                return Results.Json(new ErrorResponse("capture_link_expired"), statusCode: StatusCodes.Status410Gone);
            }

            var scope = new ResourceScope(link.Environment!.Project!.OrganizationId, link.Environment.ProjectId, link.EnvironmentId);
            if (!await permissions.HasPermissionAsync(link.CreatedByIdentityId, Permission.SecretWrite, scope, ct))
            {
                return Results.Json(new ErrorResponse("forbidden"), statusCode: StatusCodes.Status403Forbidden);
            }

            // Encrypt before opening the atomic DB transaction so crypto work never holds DB locks.
            var plaintextBytes = Encoding.UTF8.GetBytes(request.Value);
            var encrypted = await crypto.EncryptAsync(plaintextBytes, ct);
            Array.Clear(plaintextBytes, 0, plaintextBytes.Length);

            await using var tx = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(ct)
                : null;

            if (db.Database.IsRelational())
            {
                var claimed = await db.SecretCaptureLinks
                    .Where(l => l.Id == link.Id && l.UsedAt == null && l.ExpiresAt > now)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, now), ct);
                if (claimed == 0)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(ct);
                    }
                    return Results.Json(new ErrorResponse("capture_link_used_or_expired"), statusCode: StatusCodes.Status410Gone);
                }
            }
            else
            {
                link.UsedAt = now;
            }

            var existingSecret = await db.Secrets
                .SingleOrDefaultAsync(s => s.EnvironmentId == link.EnvironmentId && s.Name == link.SecretName, ct);

            Secret targetSecret;
            string mode;
            if (existingSecret is null)
            {
                mode = "create";
                targetSecret = new Secret
                {
                    Id = Guid.NewGuid(),
                    EnvironmentId = link.EnvironmentId,
                    Name = link.SecretName,
                    Type = link.SecretType,
                    Provider = link.Provider,
                    Description = link.Description,
                    OwnerId = link.CreatedByIdentityId,
                    Status = SecretStatus.Active,
                    CurrentVersion = 1,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.Secrets.Add(targetSecret);
            }
            else
            {
                if (!link.AllowRotate)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(ct);
                    }
                    return Results.Conflict(new ErrorResponse("secret_name_taken"));
                }

                if (!await SecretAccessAuthorizer.CanManageSecretAsync(db, permissions, link.CreatedByIdentityId, existingSecret, scope, ct))
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(ct);
                    }
                    return Results.Json(new ErrorResponse("forbidden"), statusCode: StatusCodes.Status403Forbidden);
                }

                if (existingSecret.Status is SecretStatus.Revoked or SecretStatus.Archived)
                {
                    if (tx is not null)
                    {
                        await tx.RollbackAsync(ct);
                    }
                    return Results.Conflict(new ErrorResponse("secret_not_active"));
                }

                mode = "rotate";
                targetSecret = existingSecret;
                targetSecret.CurrentVersion += 1;
                targetSecret.Status = SecretStatus.Active;
                targetSecret.UpdatedAt = now;
            }

            var version = new SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = targetSecret.Id,
                Version = targetSecret.CurrentVersion,
                Ciphertext = encrypted.Ciphertext,
                EncryptedDek = encrypted.EncryptedDek,
                Nonce = encrypted.Nonce,
                AuthTag = encrypted.AuthTag,
                Algorithm = encrypted.Algorithm,
                CreatedBy = link.CreatedByIdentityId,
                CreatedAt = now,
            };

            db.SecretVersions.Add(version);
            var auditActorType = Enum.TryParse<AuditActorType>(link.CreatedByActorType, out var parsedActor)
                ? parsedActor
                : AuditActorType.Service;
            db.AuditLogs.Add(AuditLogFactory.Create(
                link.CreatedByIdentityId,
                auditActorType,
                "CAPTURE_LINK_COMPLETED",
                "secret",
                targetSecret.Id,
                http.TraceIdentifier,
                AuditMetadata.Build([
                    ("captureLinkId", link.Id.ToString()),
                    ("mode", mode),
                    ("version", targetSecret.CurrentVersion.ToString()),
                ])));

            if (db.Database.IsRelational())
            {
                await db.SaveChangesAsync(ct);
                await db.SecretCaptureLinks
                    .Where(l => l.Id == link.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.CreatedSecretId, targetSecret.Id), ct);
                if (tx is not null)
                {
                    await tx.CommitAsync(ct);
                }
            }
            else
            {
                link.CreatedSecretId = targetSecret.Id;
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new SubmitCaptureLinkResponse(
                "completed",
                targetSecret.Id,
                targetSecret.Name,
                targetSecret.CurrentVersion));
        }).AllowAnonymous()
          .RequireRateLimiting("auth")
          .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(131_072));
    }

    private static void SetNoStoreHeaders(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        http.Response.Headers.Pragma = "no-cache";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
    }
}

public sealed record CreateCaptureLinkRequest(
    Guid EnvironmentId,
    string SecretName,
    SecretType SecretType = SecretType.ApiKey,
    string? Provider = null,
    string? Description = null,
    bool AllowRotate = false,
    int? TtlSeconds = null);

public sealed record CreateCaptureLinkResult(
    Guid CaptureId,
    string CaptureUrl,
    string OrganizationName,
    string ProjectName,
    string EnvironmentName,
    Guid EnvironmentId,
    string SecretName,
    string SecretType,
    bool AllowRotate,
    DateTimeOffset ExpiresAt);

public sealed record CaptureLinkStatusResult(
    Guid CaptureId,
    string Status,
    Guid? SecretId,
    Guid EnvironmentId,
    string SecretName,
    string SecretType,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt);

public sealed record PublicCaptureLinkMetadataResponse(
    string OrganizationName,
    string ProjectName,
    string EnvironmentName,
    string SecretName,
    string SecretType,
    string? Description,
    bool AllowRotate,
    DateTimeOffset ExpiresAt);

public sealed record SubmitCaptureLinkRequest(string Value);

public sealed record SubmitCaptureLinkResponse(
    string Status,
    Guid SecretId,
    string SecretName,
    int Version);
