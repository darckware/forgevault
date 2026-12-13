using System.Security.Claims;
using ForgeVault.Api.Auditing;
using ForgeVault.Application.Auth;
using ForgeVault.Application.Authorization;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

// M13 — closes a gap present since the very first commit: there was no way to create a
// human User account except a direct INSERT against the database (every test file's
// CreateAuthenticatedClientAsync helper does exactly that). Same shape as the gap
// RoleAssignmentEndpoints (M9) closed for role grants: an Owner/Admin can now do this
// through the app itself, gated by the new UserManage permission.
public static class UserEndpoints
{
    public static void MapUserEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/users").RequireAuthorization();

        group.MapPost("/", async (
            CreateUserRequest request,
            ForgeVaultDbContext db,
            IPasswordHasher passwordHasher,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var callerId = user.GetUserId();
            if (!await HasOrganizationUserManageAsync(db, callerId, ct))
            {
                return Results.Forbid();
            }

            var email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
            var username = string.IsNullOrWhiteSpace(request.Username) ? null : request.Username.Trim();

            if (email is null && username is null)
            {
                return Results.Json(new ErrorResponse("email_or_username_required"), statusCode: StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
            {
                return Results.Json(new ErrorResponse("password_too_short"), statusCode: StatusCodes.Status400BadRequest);
            }

            if (email is not null && await db.Users.AnyAsync(u => u.Email == email, ct))
            {
                return Results.Conflict(new ErrorResponse("email_taken"));
            }

            if (username is not null && await db.Users.AnyAsync(u => u.Username == username, ct))
            {
                return Results.Conflict(new ErrorResponse("username_taken"));
            }

            var profile = request.AccessProfile ?? UserAccessProfile.User;
            if (!Enum.IsDefined(profile))
            {
                return Results.Json(new ErrorResponse("invalid_access_profile"), statusCode: StatusCodes.Status400BadRequest);
            }
            ResourceScope? assignmentScope = null;
            if (request.OrganizationId is { } orgId)
            {
                assignmentScope = await RoleAssignmentScopeResolver.ResolveAsync(db, RoleScopeType.Organization, orgId, ct);
                if (assignmentScope is null)
                {
                    return Results.NotFound(new ErrorResponse("organization_not_found"));
                }

                if (!await permissions.HasPermissionAsync(callerId, Permission.RoleAssignmentWrite, assignmentScope, ct))
                {
                    return Results.Forbid();
                }
            }

            var now = DateTimeOffset.UtcNow;
            var newUser = new User
            {
                Id = Guid.NewGuid(),
                Email = email,
                PasswordHash = passwordHasher.Hash(request.Password),
                Username = username,
                FirstName = string.IsNullOrWhiteSpace(request.FirstName) ? null : request.FirstName.Trim(),
                LastName = string.IsNullOrWhiteSpace(request.LastName) ? null : request.LastName.Trim(),
                AccessProfile = profile,
                IsAdmin = profile == UserAccessProfile.Admin,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            };

            db.Users.Add(newUser);
            db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), "USER_CREATED", "user", newUser.Id, http.TraceIdentifier));

            if (request.OrganizationId is { } grantedOrgId && assignmentScope is not null)
            {
                var assignment = new RoleAssignment
                {
                    Id = Guid.NewGuid(),
                    IdentityId = newUser.Id,
                    Role = MapProfileToRole(profile),
                    ScopeType = RoleScopeType.Organization,
                    ScopeId = grantedOrgId,
                    CreatedAt = now,
                };
                db.RoleAssignments.Add(assignment);
                db.AuditLogs.Add(AuditLogFactory.Create(
                    callerId, user.GetActorType(), "ACCESS_GRANTED", "role_assignment", assignment.Id, http.TraceIdentifier));
            }

            await db.SaveChangesAsync(ct);

            return Results.Created($"/api/v1/users/{newUser.Id}", ToResponse(newUser));
        });

        group.MapGet("/", async (
            ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (!await HasOrganizationUserManageAsync(db, user.GetUserId(), ct))
            {
                return Results.Forbid();
            }

            var users = await db.Users.OrderBy(u => u.Email ?? u.Username).ToListAsync(ct);
            return Results.Ok(users.Select(ToResponse));
        });

        group.MapPost("/{id:guid}/deactivate", async (
            Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
            await SetActiveAsync(id, isActive: false, "USER_DEACTIVATED", db, permissions, user, http, ct));

        group.MapPost("/{id:guid}/reactivate", async (
            Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
            await SetActiveAsync(id, isActive: true, "USER_REACTIVATED", db, permissions, user, http, ct));

        // Admin-side profile edit — Username/IsAdmin specifically stay out of
        // PUT /api/v1/auth/me (self-service) on purpose, same boundary ForgeHub draws
        // between SelfUserUpdate and its admin-only /users/{id} route. IsAdmin here is the
        // cosmetic badge only (see User.IsAdmin) — never a Permission bypass.
        group.MapPatch("/{id:guid}", async (
            Guid id,
            UpdateUserRequest request,
            ForgeVaultDbContext db,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var callerId = user.GetUserId();
            var target = await db.Users.FindAsync([id], ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (!await CanManageUserAsync(db, permissions, callerId, id, ct))
            {
                return Results.Forbid();
            }

            var nextEmail = request.Email is not null
                ? (string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim())
                : target.Email;
            var nextUsername = request.Username is not null
                ? (string.IsNullOrWhiteSpace(request.Username) ? null : request.Username.Trim())
                : target.Username;

            if (nextEmail is null && nextUsername is null)
            {
                return Results.Json(new ErrorResponse("email_or_username_required"), statusCode: StatusCodes.Status400BadRequest);
            }

            if (request.Email is not null)
            {
                if (nextEmail is not null && await db.Users.AnyAsync(u => u.Id != id && u.Email == nextEmail, ct))
                {
                    return Results.Conflict(new ErrorResponse("email_taken"));
                }

                target.Email = nextEmail;
            }

            if (request.Username is not null)
            {
                if (nextUsername is not null && await db.Users.AnyAsync(u => u.Id != id && u.Username == nextUsername, ct))
                {
                    return Results.Conflict(new ErrorResponse("username_taken"));
                }

                target.Username = nextUsername;
            }

            if (request.FirstName is not null)
            {
                target.FirstName = string.IsNullOrWhiteSpace(request.FirstName) ? null : request.FirstName.Trim();
            }

            if (request.LastName is not null)
            {
                target.LastName = string.IsNullOrWhiteSpace(request.LastName) ? null : request.LastName.Trim();
            }

            if (request.AccessProfile is { } newProfile)
            {
                if (!Enum.IsDefined(newProfile))
                {
                    return Results.Json(new ErrorResponse("invalid_access_profile"), statusCode: StatusCodes.Status400BadRequest);
                }

                if (target.AccessProfile != newProfile)
                {
                    if (id == callerId)
                    {
                        return Results.Conflict(new ErrorResponse("cannot_change_own_profile"));
                    }

                    var previousProfile = target.AccessProfile;
                    if (!await SyncOrganizationProfileRoleAsync(
                        db, permissions, callerId, user.GetActorType(), target.Id, previousProfile, newProfile, http.TraceIdentifier, ct))
                    {
                        return Results.Forbid();
                    }

                    target.AccessProfile = newProfile;
                    target.IsAdmin = newProfile == UserAccessProfile.Admin;
                    db.AuditLogs.Add(AuditLogFactory.Create(
                        callerId, user.GetActorType(), "USER_PROFILE_UPDATED", "user", target.Id, http.TraceIdentifier));
                }
            }
            else if (request.IsAdmin is { } isAdmin && target.IsAdmin != isAdmin)
            {
                if (id == callerId)
                {
                    return Results.Conflict(new ErrorResponse("cannot_change_own_profile"));
                }

                var previousProfile = target.AccessProfile;
                var nextProfile = isAdmin ? UserAccessProfile.Admin : UserAccessProfile.User;
                if (!await SyncOrganizationProfileRoleAsync(
                    db, permissions, callerId, user.GetActorType(), target.Id, previousProfile, nextProfile, http.TraceIdentifier, ct))
                {
                    return Results.Forbid();
                }

                target.IsAdmin = isAdmin;
                target.AccessProfile = nextProfile;
                db.AuditLogs.Add(AuditLogFactory.Create(
                    callerId, user.GetActorType(), isAdmin ? "USER_ADMIN_BADGE_GRANTED" : "USER_ADMIN_BADGE_REVOKED", "user", target.Id, http.TraceIdentifier));
            }

            target.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToResponse(target));
        });

        // Admin password reset — passwords are one-way PBKDF2-hashed and can never be
        // retrieved after creation, so rotation/revocation generates a fresh password and
        // immediately revokes every active refresh token for the target account.
        group.MapPost("/{id:guid}/reset-password", async (
            Guid id,
            ResetUserPasswordRequest request,
            ForgeVaultDbContext db,
            IPasswordHasher passwordHasher,
            IPermissionChecker permissions,
            ClaimsPrincipal user,
            HttpContext http,
            CancellationToken ct) =>
        {
            var callerId = user.GetUserId();
            var target = await db.Users.FindAsync([id], ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (!await CanManageUserAsync(db, permissions, callerId, id, ct))
            {
                return Results.Forbid();
            }

            if (id == callerId)
            {
                return Results.Json(new ErrorResponse("cannot_reset_own_password"), statusCode: StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length < 8)
            {
                return Results.Json(new ErrorResponse("password_too_short"), statusCode: StatusCodes.Status400BadRequest);
            }

            var now = DateTimeOffset.UtcNow;
            target.PasswordHash = passwordHasher.Hash(request.NewPassword);
            target.UpdatedAt = now;

            var activeTokens = await db.RefreshTokens
                .Where(t => t.UserId == id && t.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var token in activeTokens)
            {
                token.RevokedAt = now;
            }

            db.AuditLogs.Add(AuditLogFactory.Create(
                callerId, user.GetActorType(), "USER_PASSWORD_RESET", "user", target.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.Ok(new ResetUserPasswordResponse(true));
        });

        // Hard delete — the CRUD verb deactivate/reactivate never covered (those keep the
        // row, audit trail and RoleAssignments intact; this actually removes the identity).
        // Meant for cleaning up an account that should never have existed (a mistaken
        // invite, leftover test data), not routine offboarding — deactivate is the
        // reversible, audit-preserving choice for that.
        group.MapDelete("/{id:guid}", async (
            Guid id, ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct) =>
        {
            var callerId = user.GetUserId();
            var target = await db.Users.FindAsync([id], ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (!await CanManageUserAsync(db, permissions, callerId, id, ct))
            {
                return Results.Forbid();
            }

            if (id == callerId)
            {
                // Same "don't let an actor strand itself" principle as deactivate — deleting
                // your own account here would leave a caller mid-request with no way back.
                return Results.Json(new ErrorResponse("cannot_delete_self"), statusCode: StatusCodes.Status409Conflict);
            }

            // RoleAssignment.IdentityId is a soft reference (module 04 — no FK to any
            // identity table, since an identity can be a User or a ServiceAccount). Deleting
            // the User row wouldn't fail without this, but would leave live-looking
            // RoleAssignment rows pointing at an identity that no longer exists — revoke them
            // explicitly first, same audited action a real RoleAssignmentEndpoints revoke
            // would produce, not silent orphaning.
            var activeAssignments = await db.RoleAssignments
                .Where(r => r.IdentityId == id && r.RevokedAt == null)
                .ToListAsync(ct);
            var now = DateTimeOffset.UtcNow;
            foreach (var assignment in activeAssignments)
            {
                assignment.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), "ACCESS_REVOKED", "role_assignment", assignment.Id, http.TraceIdentifier));
            }

            var activeGrants = await db.SecretAccessGrants
                .Where(g => g.IdentityId == id && g.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var grant in activeGrants)
            {
                grant.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), "SECRET_ACCESS_REVOKED", "secret_access_grant", grant.Id, http.TraceIdentifier));
            }

            var mcpAssignments = await db.McpServerAssignments
                .Where(a => a.IdentityId == id && a.RevokedAt == null)
                .ToListAsync(ct);
            foreach (var mcpAssignment in mcpAssignments)
            {
                mcpAssignment.RevokedAt = now;
                db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), "MCP_SERVER_ASSIGNMENT_REVOKED", "mcp_server_assignment", mcpAssignment.Id, http.TraceIdentifier));
            }

            db.Users.Remove(target);
            db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), "USER_DELETED", "user", target.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);

            return Results.NoContent();
        });
    }

    private static async Task<IResult> SetActiveAsync(
        Guid id, bool isActive, string auditAction,
        ForgeVaultDbContext db, IPermissionChecker permissions, ClaimsPrincipal user, HttpContext http, CancellationToken ct)
    {
        var callerId = user.GetUserId();
        var target = await db.Users.FindAsync([id], ct);
        if (target is null)
        {
            return Results.NotFound();
        }

        if (!await CanManageUserAsync(db, permissions, callerId, id, ct))
        {
            return Results.Forbid();
        }

        if (id == callerId && !isActive)
        {
            // Deactivating your own account through this endpoint would leave a caller
            // locked out with no other Owner/Admin necessarily available — same
            // "don't let an actor strand itself" principle already applied elsewhere
            // (e.g. an agent can't grant itself Owner in admin.role.grant).
            return Results.Json(new ErrorResponse("cannot_deactivate_self"), statusCode: StatusCodes.Status409Conflict);
        }

        if (target.IsActive != isActive)
        {
            target.IsActive = isActive;
            target.UpdatedAt = DateTimeOffset.UtcNow;
            if (!isActive)
            {
                await db.RefreshTokens
                    .Where(t => t.UserId == id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow), ct);
            }
            db.AuditLogs.Add(AuditLogFactory.Create(callerId, user.GetActorType(), auditAction, "user", target.Id, http.TraceIdentifier));
            await db.SaveChangesAsync(ct);
        }

        return Results.Ok(ToResponse(target));
    }

    private static async Task<bool> HasOrganizationUserManageAsync(ForgeVaultDbContext db, Guid callerId, CancellationToken ct) =>
        await db.RoleAssignments.AnyAsync(r => r.IdentityId == callerId && r.RevokedAt == null &&
            r.ScopeType == RoleScopeType.Organization && (r.Role == Role.Owner || r.Role == Role.Admin), ct);

    private static async Task<bool> CanManageUserAsync(
        ForgeVaultDbContext db, IPermissionChecker permissions, Guid callerId, Guid targetId, CancellationToken ct)
    {
        var assignments = await db.RoleAssignments
            .Where(r => r.IdentityId == targetId && r.RevokedAt == null)
            .Select(r => new { r.ScopeType, r.ScopeId, r.Role })
            .ToListAsync(ct);

        if (assignments.Count == 0)
        {
            return await HasOrganizationUserManageAsync(db, callerId, ct);
        }

        var hasAnyOrgAdmin = await HasOrganizationUserManageAsync(db, callerId, ct);
        var targetIsAgentUser = await SecretAccessAuthorizer.IsAgentUserAsync(db, targetId, ct);
        foreach (var assignment in assignments)
        {
            var scope = await RoleAssignmentScopeResolver.ResolveAsync(db, assignment.ScopeType, assignment.ScopeId, ct);
            if (scope is null)
            {
                return false;
            }

            if (await permissions.HasPermissionAsync(callerId, Permission.UserManage, scope, ct))
            {
                continue;
            }

            // Agent users automatically receive ProjectAdmin on organizations they create;
            // never let a self-created org lock system Owners/Admins out of managing the Agent,
            // while strictly preserving cross-org isolation between normal Org Owners/Admins.
            var isAgentOwnedOrg = targetIsAgentUser &&
                assignment.ScopeType == RoleScopeType.Organization &&
                assignment.Role == Role.ProjectAdmin &&
                await db.Organizations.AnyAsync(o => o.Id == assignment.ScopeId && o.CreatedBy == targetId, ct);
            if (isAgentOwnedOrg && hasAnyOrgAdmin)
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static async Task<bool> SyncOrganizationProfileRoleAsync(
        ForgeVaultDbContext db,
        IPermissionChecker permissions,
        Guid callerId,
        AuditActorType actorType,
        Guid targetUserId,
        UserAccessProfile previousProfile,
        UserAccessProfile newProfile,
        string traceId,
        CancellationToken ct)
    {
        var previousRole = MapProfileToRole(previousProfile);
        var nextRole = MapProfileToRole(newProfile);
        if (previousRole == nextRole)
        {
            return true;
        }

        var orgAssignments = await db.RoleAssignments
            .Where(r => r.IdentityId == targetUserId && r.ScopeType == RoleScopeType.Organization && r.RevokedAt == null && r.Role == previousRole)
            .ToListAsync(ct);

        // Fail closed before mutating anything if the caller lacks RoleAssignmentWrite on any
        // organization where a profile-mapped role would be changed.
        foreach (var oldAssignment in orgAssignments)
        {
            var orgScope = new ResourceScope(oldAssignment.ScopeId, null, null);
            if (!await permissions.HasPermissionAsync(callerId, Permission.RoleAssignmentWrite, orgScope, ct))
            {
                return false;
            }
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var oldAssignment in orgAssignments)
        {
            oldAssignment.RevokedAt = now;
            db.AuditLogs.Add(AuditLogFactory.Create(
                callerId, actorType, "ACCESS_REVOKED", "role_assignment", oldAssignment.Id, traceId));

            var alreadyHasNext = await db.RoleAssignments.AnyAsync(
                r => r.IdentityId == targetUserId &&
                     r.ScopeType == RoleScopeType.Organization &&
                     r.ScopeId == oldAssignment.ScopeId &&
                     r.Role == nextRole &&
                     r.RevokedAt == null, ct);

            if (!alreadyHasNext)
            {
                var nextAssignment = new RoleAssignment
                {
                    Id = Guid.NewGuid(),
                    IdentityId = targetUserId,
                    Role = nextRole,
                    ScopeType = RoleScopeType.Organization,
                    ScopeId = oldAssignment.ScopeId,
                    CreatedAt = now,
                };
                db.RoleAssignments.Add(nextAssignment);
                db.AuditLogs.Add(AuditLogFactory.Create(
                    callerId, actorType, "ACCESS_GRANTED", "role_assignment", nextAssignment.Id, traceId));
            }
        }

        // When downgrading an Agent user to User, also revoke ProjectAdmin on orgs they
        // created so they do not retain write roles after losing Agent own-secrets guardrails.
        if (previousProfile == UserAccessProfile.Agent && newProfile == UserAccessProfile.User)
        {
            var ownedOrgIds = await db.Organizations
                .Where(o => o.CreatedBy == targetUserId)
                .Select(o => o.Id)
                .ToListAsync(ct);

            if (ownedOrgIds.Count > 0)
            {
                var agentProjectAdmins = await db.RoleAssignments
                    .Where(r => r.IdentityId == targetUserId &&
                                r.ScopeType == RoleScopeType.Organization &&
                                ownedOrgIds.Contains(r.ScopeId) &&
                                r.Role == Role.ProjectAdmin &&
                                r.RevokedAt == null)
                    .ToListAsync(ct);

                if (agentProjectAdmins.Count > 0 && !await HasOrganizationUserManageAsync(db, callerId, ct))
                {
                    return false;
                }

                var downgradeNow = DateTimeOffset.UtcNow;
                foreach (var pa in agentProjectAdmins)
                {
                    pa.RevokedAt = downgradeNow;
                    db.AuditLogs.Add(AuditLogFactory.Create(
                        callerId, actorType, "ACCESS_REVOKED", "role_assignment", pa.Id, traceId));
                }
            }
        }

        return true;
    }

    private static Role MapProfileToRole(UserAccessProfile profile) => profile switch
    {
        UserAccessProfile.Admin => Role.Admin,
        UserAccessProfile.Agent => Role.Agent,
        _ => Role.ReadOnly,
    };

    private static UserResponse ToResponse(User user) => new(
        user.Id, user.Email, user.MfaEnabled, user.IsActive,
        user.Username, user.FirstName, user.LastName, user.AvatarDataUrl, user.IsAdmin, user.AccessProfile,
        user.CreatedAt);
}

public sealed record CreateUserRequest(
    string? Email,
    string Password,
    string? Username = null,
    string? FirstName = null,
    string? LastName = null,
    UserAccessProfile? AccessProfile = null,
    Guid? OrganizationId = null);

public sealed record UpdateUserRequest(
    string? Username = null,
    string? FirstName = null,
    string? LastName = null,
    bool? IsAdmin = null,
    UserAccessProfile? AccessProfile = null,
    string? Email = null);

public sealed record ResetUserPasswordRequest(string NewPassword);

public sealed record ResetUserPasswordResponse(bool Reset);

public sealed record UserResponse(
    Guid Id, string? Email, bool MfaEnabled, bool IsActive,
    string? Username, string? FirstName, string? LastName, string? AvatarDataUrl, bool IsAdmin, UserAccessProfile AccessProfile,
    DateTimeOffset CreatedAt);
