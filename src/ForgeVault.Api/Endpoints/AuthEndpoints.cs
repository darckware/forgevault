using System.Security.Claims;
using ForgeVault.Api;
using ForgeVault.Application.Auth;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ForgeVault.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/auth");

        group.MapPost("/login", async (LoginRequest request, IAuthService authService, IRecaptchaVerifier recaptcha, CancellationToken ct) =>
        {
            // Step 2 of MFA login uses the short-lived signed MfaChallengeToken issued only after
            // step 1 passed password + reCAPTCHA — arbitrary mfaCode values can no longer bypass reCAPTCHA.
            if (!string.IsNullOrWhiteSpace(request.MfaChallengeToken))
            {
                var mfaOutcome = await authService.CompleteMfaLoginAsync(
                    request.MfaChallengeToken, request.MfaCode ?? string.Empty, ct);
                return ToHttpResult(mfaOutcome);
            }

            if (!await recaptcha.VerifyAsync(request.RecaptchaToken, ct))
            {
                return Results.Json(new ErrorResponse("recaptcha_failed"), statusCode: StatusCodes.Status401Unauthorized);
            }

            var outcome = await authService.LoginAsync(request.Email ?? string.Empty, request.Password ?? string.Empty, request.MfaCode, ct);
            return ToHttpResult(outcome);
        }).RequireRateLimiting("auth");

        group.MapPost("/refresh", async (RefreshRequest request, IAuthService authService, CancellationToken ct) =>
        {
            var outcome = await authService.RefreshAsync(request.RefreshToken, ct);
            return ToHttpResult(outcome);
        }).RequireRateLimiting("auth");

        group.MapPost("/logout", async (LogoutRequest request, IAuthService authService, CancellationToken ct) =>
        {
            await authService.LogoutAsync(request.RefreshToken, ct);
            return Results.NoContent();
        }).RequireRateLimiting("auth");

        // M15: now backed by a DB read instead of pure JWT claims — Username/FirstName/
        // LastName/AvatarDataUrl/IsAdmin don't exist on the token (an avatar data URL in
        // particular has no business being carried around in every request's Authorization
        // header), so the claim-only shortcut this endpoint used before no longer covers the
        // full profile.
        group.MapGet("/me", async (ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var entity = await db.Users.FindAsync([user.GetUserId()], ct);
            return entity is null ? Results.NotFound() : Results.Ok(ToMeResponse(entity));
        }).RequireAuthorization();

        // Self-service profile edit — deliberately excludes Username/Email/IsAdmin/IsActive/
        // password, same boundary ForgeHub's SelfUserUpdate draws (those stay behind
        // UserManage on the admin-only PATCH /api/v1/users/{id}). No permission beyond being
        // authenticated: every identity may edit its own display name/avatar.
        group.MapPut("/me", async (UpdateMeRequest request, ForgeVaultDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (request.AvatarDataUrl is { Length: > 0 } avatar)
            {
                if (avatar.Length > 512_000)
                {
                    return Results.Json(new ErrorResponse("avatar_too_large"), statusCode: StatusCodes.Status400BadRequest);
                }

                // Raster allowlist only — explicitly excludes data:image/svg+xml (stored XSS vector).
                var isAllowedRaster =
                    avatar.StartsWith("data:image/png;base64,", StringComparison.Ordinal) ||
                    avatar.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ||
                    avatar.StartsWith("data:image/webp;base64,", StringComparison.Ordinal);
                if (!isAllowedRaster)
                {
                    return Results.Json(new ErrorResponse("avatar_must_be_png_jpeg_or_webp"), statusCode: StatusCodes.Status400BadRequest);
                }
            }

            var entity = await db.Users.FindAsync([user.GetUserId()], ct);
            if (entity is null)
            {
                return Results.NotFound();
            }

            if (request.FirstName is not null)
            {
                entity.FirstName = request.FirstName.Length == 0 ? null : request.FirstName;
            }

            if (request.LastName is not null)
            {
                entity.LastName = request.LastName.Length == 0 ? null : request.LastName;
            }

            if (request.AvatarDataUrl is not null)
            {
                entity.AvatarDataUrl = request.AvatarDataUrl.Length == 0 ? null : request.AvatarDataUrl;
            }

            entity.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            return Results.Ok(ToMeResponse(entity));
        }).RequireAuthorization();

        group.MapPost("/change-password", async (ChangePasswordRequest request, IAuthService authService, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (request.NewPassword.Length < 8)
            {
                return Results.Json(new ErrorResponse("password_too_short"), statusCode: StatusCodes.Status400BadRequest);
            }

            var changed = await authService.ChangePasswordAsync(user.GetUserId(), request.CurrentPassword, request.NewPassword, ct);
            return changed
                ? Results.Ok(new ChangePasswordResponse(true))
                : Results.Json(new ErrorResponse("invalid_credentials"), statusCode: StatusCodes.Status401Unauthorized);
        }).RequireAuthorization().RequireRateLimiting("auth");

        // docs/modules/02_IDENTITY_AND_AUTHENTICATION.md §5 UC-05 (M6). Enrolling alone does
        // not enable MFA — the account must also complete /mfa/verify with a real code.
        // Rejects with 409 when MFA is already enabled (prevents silent TOTP takeover).
        group.MapPost("/mfa/enroll", async (IAuthService authService, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var enrollment = await authService.EnrollMfaAsync(user.GetUserId(), ct);
            return enrollment is null
                ? Results.Json(new ErrorResponse("mfa_already_enabled"), statusCode: StatusCodes.Status409Conflict)
                : Results.Ok(new MfaEnrollResponse(enrollment.Base32Secret, enrollment.OtpAuthUri));
        }).RequireAuthorization().RequireRateLimiting("auth");

        group.MapPost("/mfa/verify", async (MfaVerifyRequest request, IAuthService authService, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var verified = await authService.VerifyMfaAsync(user.GetUserId(), request.Code, ct);
            return verified
                ? Results.Ok(new MfaVerifyResponse(true))
                : Results.Json(new ErrorResponse("invalid_mfa_code"), statusCode: StatusCodes.Status401Unauthorized);
        }).RequireAuthorization().RequireRateLimiting("auth");

        // Requires the current password, same principle as change-password: turning off a
        // security control must not be possible with only a still-open/stolen session.
        group.MapPost("/mfa/disable", async (DisableMfaRequest request, IAuthService authService, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var disabled = await authService.DisableMfaAsync(user.GetUserId(), request.CurrentPassword, ct);
            return disabled
                ? Results.Ok(new MfaVerifyResponse(false))
                : Results.Json(new ErrorResponse("invalid_credentials"), statusCode: StatusCodes.Status401Unauthorized);
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    // Named records (rather than anonymous objects) so the response shape is explicit and
    // consistently serialized by ASP.NET Core's default camelCase JSON policy.
    private static IResult ToHttpResult(AuthOutcome outcome) => outcome switch
    {
        AuthSuccess success => Results.Ok(new LoginResponse(success.AccessToken, success.RefreshToken, success.ExpiresAt)),
        AuthMfaRequired mfaRequired => Results.Json(
            new MfaRequiredErrorResponse("mfa_required", mfaRequired.MfaChallengeToken),
            statusCode: StatusCodes.Status401Unauthorized),
        AuthFailure failure => Results.Json(new ErrorResponse(failure.Reason), statusCode: StatusCodes.Status401Unauthorized),
        _ => Results.Problem(),
    };

    private static MeResponse ToMeResponse(ForgeVault.Domain.Entities.User user) => new(
        user.Id.ToString(), user.Email, user.MfaEnabled, user.Username, user.FirstName, user.LastName, user.AvatarDataUrl, user.IsAdmin, user.AccessProfile);
}

// Email is still the wire field name for backward compatibility, but its value is passed
// straight through to LoginAsync(emailOrUsername, ...) — a User's Username works here too.
public sealed record LoginRequest(
    string? Email = null,
    string? Password = null,
    string? MfaCode = null,
    string? RecaptchaToken = null,
    string? MfaChallengeToken = null);

public sealed record RefreshRequest(string RefreshToken);

public sealed record LogoutRequest(string RefreshToken);

public sealed record MfaVerifyRequest(string Code);

public sealed record DisableMfaRequest(string CurrentPassword);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record LoginResponse(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

public sealed record ErrorResponse(string Error);

public sealed record MfaRequiredErrorResponse(string Error, string MfaChallengeToken);

public sealed record MeResponse(
    string Id, string? Email, bool MfaEnabled,
    string? Username, string? FirstName, string? LastName, string? AvatarDataUrl, bool IsAdmin, ForgeVault.Domain.Entities.UserAccessProfile AccessProfile);

public sealed record UpdateMeRequest(string? FirstName, string? LastName, string? AvatarDataUrl);

public sealed record MfaEnrollResponse(string Base32Secret, string OtpAuthUri);

public sealed record MfaVerifyResponse(bool Enabled);

public sealed record ChangePasswordResponse(bool Changed);
