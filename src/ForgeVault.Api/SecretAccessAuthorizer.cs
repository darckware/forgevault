using ForgeVault.Application.Authorization;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api;

// A RoleAssignment (module 04) is scope-wide: an identity granted SecretReadValue at an
// Environment sees every Secret in it. SecretAccessGrant is the narrower alternative — "this
// specific identity may read this specific Secret" — for an agent that should get exactly
// one credential (a site login, a DB credential, a provider token) without also getting
// everything else in the Environment. Same design principle McpServerAssignment already
// uses for self-render (McpAssignmentRenderer: "self-render trusts the assignment"),
// generalized here so it also works against GET /secrets/{id}/value directly, not only MCP
// config rendering. Shared by SecretEndpoints (REST) and VaultTools (MCP) so the two
// surfaces never diverge on who is allowed to read or manage a secret. Restricted secrets
// ignore all roles (including Owner/Admin) and require an active per-secret grant.
// User accounts with AccessProfile == UserAccessProfile.Agent are further restricted to
// secrets they created themselves (OwnerId == identityId) for scope-wide RBAC; ServiceAccount
// identities are unaffected because they are not rows in Users.
internal static class SecretAccessAuthorizer
{
    public static Task<bool> IsAgentUserAsync(
        ForgeVaultDbContext db, Guid identityId, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == identityId && u.AccessProfile == UserAccessProfile.Agent, ct);

    public static async Task<bool> CanManageSecretAsync(
        ForgeVaultDbContext db, IPermissionChecker permissions, Guid identityId, Secret secret, ResourceScope scope, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync(identityId, Permission.SecretWrite, scope, ct))
        {
            return false;
        }

        if (await IsAgentUserAsync(db, identityId, ct) && secret.OwnerId != identityId)
        {
            return false;
        }

        return true;
    }

    public static async Task<bool> CanReadMetadataAsync(
        ForgeVaultDbContext db, IPermissionChecker permissions, Guid identityId, Guid secretId, ResourceScope scope, CancellationToken ct)
    {
        var secret = await db.Secrets
            .Where(s => s.Id == secretId)
            .Select(s => new { s.OwnerId })
            .SingleOrDefaultAsync(ct);
        if (secret is null) return false;

        var isAgentUser = await IsAgentUserAsync(db, identityId, ct);
        if (!isAgentUser || secret.OwnerId == identityId)
        {
            if (await permissions.HasPermissionAsync(identityId, Permission.SecretWrite, scope, ct) ||
                await permissions.HasPermissionAsync(identityId, Permission.SecretReadValue, scope, ct))
            {
                return true;
            }
        }

        return await db.SecretAccessGrants.AnyAsync(
            g => g.SecretId == secretId && g.IdentityId == identityId && g.RevokedAt == null, ct);
    }

    public static async Task<bool> CanReadValueAsync(
        ForgeVaultDbContext db, IPermissionChecker permissions, Guid identityId, Guid secretId, ResourceScope scope, CancellationToken ct)
    {
        var secret = await db.Secrets
            .Where(s => s.Id == secretId)
            .Select(s => new { s.OwnerId, s.Restricted })
            .SingleOrDefaultAsync(ct);
        if (secret is null) return false;

        var isAgentUser = await IsAgentUserAsync(db, identityId, ct);
        if (!secret.Restricted &&
            (!isAgentUser || secret.OwnerId == identityId) &&
            await permissions.HasPermissionAsync(identityId, Permission.SecretReadValue, scope, ct))
        {
            return true;
        }

        return await db.SecretAccessGrants.AnyAsync(
            g => g.SecretId == secretId && g.IdentityId == identityId && g.RevokedAt == null, ct);
    }
}
