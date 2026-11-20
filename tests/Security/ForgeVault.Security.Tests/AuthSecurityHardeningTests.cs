using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ForgeVault.Application.Auth;
using ForgeVault.Application.Security;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.Security.Tests;

public sealed class AuthSecurityHardeningTests(LoggingWebApplicationFactory factory) : IClassFixture<LoggingWebApplicationFactory>
{
    [Fact]
    public async Task SystemVersion_RequiresAuthentication()
    {
        var anonymous = factory.CreateClient();
        var unauthResponse = await anonymous.GetAsync("/api/v1/system/version");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResponse.StatusCode);

        var helper = new ServiceAccountDeleteTests(factory);
        var (authenticated, _) = await helper.CreateAuthenticatedClientAsync();
        var authResponse = await authenticated.GetAsync("/api/v1/system/version");
        Assert.Equal(HttpStatusCode.OK, authResponse.StatusCode);
    }

    [Fact]
    public async Task AvatarUpload_RejectsSvg_AndAcceptsPng()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (client, _) = await helper.CreateAuthenticatedClientAsync();

        var svgResponse = await client.PutAsJsonAsync("/api/v1/auth/me", new
        {
            avatarDataUrl = "data:image/svg+xml;base64,PHN2Zy8+",
        });
        Assert.Equal(HttpStatusCode.BadRequest, svgResponse.StatusCode);

        var pngResponse = await client.PutAsJsonAsync("/api/v1/auth/me", new
        {
            avatarDataUrl = "data:image/png;base64,iVBORw0KGgo=",
        });
        Assert.Equal(HttpStatusCode.OK, pngResponse.StatusCode);
    }

    [Fact]
    public async Task MfaEnroll_WhenAlreadyEnabled_Returns409Conflict()
    {
        var helper = new ServiceAccountDeleteTests(factory);
        var (client, userId) = await helper.CreateAuthenticatedClientAsync();

        var firstEnroll = await client.PostAsync("/api/v1/auth/mfa/enroll", content: null);
        Assert.Equal(HttpStatusCode.OK, firstEnroll.StatusCode);

        var code = await ComputeCurrentTotpCodeAsync(userId);
        var verify = await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        // Second enroll must be rejected so an active TOTP secret cannot be silently overwritten.
        var secondEnroll = await client.PostAsync("/api/v1/auth/mfa/enroll", content: null);
        Assert.Equal(HttpStatusCode.Conflict, secondEnroll.StatusCode);
    }

    [Fact]
    public async Task MfaChallengeToken_CompletesLogin_AndLogoutRevokesRefreshToken()
    {
        var email = $"mfa-sec-{Guid.NewGuid():N}@example.test";
        const string password = "correct horse battery staple";
        var userId = Guid.NewGuid();
        var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            db.Users.Add(new ForgeVault.Domain.Entities.User
            {
                Id = userId,
                Email = email,
                PasswordHash = hasher.Hash(password),
                IsActive = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // Login step 1 (before MFA) and enroll MFA
        var initialLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, initialLogin.StatusCode);
        var initialSession = await initialLogin.Content.ReadFromJsonAsync<LoginDto>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", initialSession!.AccessToken);

        var enrollRes = await client.PostAsync("/api/v1/auth/mfa/enroll", content: null);
        Assert.Equal(HttpStatusCode.OK, enrollRes.StatusCode);
        var currentCode = await ComputeCurrentTotpCodeAsync(userId);
        var verifyRes = await client.PostAsJsonAsync("/api/v1/auth/mfa/verify", new { code = currentCode });
        Assert.Equal(HttpStatusCode.OK, verifyRes.StatusCode);

        // New login step 1 returns mfa_required + mfaChallengeToken
        var anon = factory.CreateClient();
        var step1 = await anon.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.Unauthorized, step1.StatusCode);
        var challenge = await step1.Content.ReadFromJsonAsync<MfaChallengeDto>();
        Assert.Equal("mfa_required", challenge!.Error);
        Assert.False(string.IsNullOrWhiteSpace(challenge.MfaChallengeToken));

        // Bogus challenge token is rejected
        var bogusStep2 = await anon.PostAsJsonAsync("/api/v1/auth/login", new
        {
            mfaChallengeToken = "not-a-valid-jwt",
            mfaCode = currentCode,
        });
        Assert.Equal(HttpStatusCode.Unauthorized, bogusStep2.StatusCode);

        // Valid challenge token + TOTP completes login without resending password
        var step2 = await anon.PostAsJsonAsync("/api/v1/auth/login", new
        {
            mfaChallengeToken = challenge.MfaChallengeToken,
            mfaCode = currentCode,
        });
        Assert.Equal(HttpStatusCode.OK, step2.StatusCode);
        var mfaSession = await step2.Content.ReadFromJsonAsync<LoginDto>();
        Assert.NotNull(mfaSession);

        // Logout revokes the refresh token server-side
        var logout = await anon.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = mfaSession!.RefreshToken });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var refreshAfterLogout = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = mfaSession.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refreshAfterLogout.StatusCode);
    }

    private async Task<string> ComputeCurrentTotpCodeAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var crypto = scope.ServiceProvider.GetRequiredService<IEnvelopeEncryptionService>();
        var totp = scope.ServiceProvider.GetRequiredService<ITotpService>();

        var user = await db.Users.SingleAsync(u => u.Id == userId);
        var payload = new EncryptedPayload(
            user.MfaSecretCiphertext!, user.MfaSecretEncryptedDek!, user.MfaSecretNonce!, user.MfaSecretAuthTag!, user.MfaSecretAlgorithm!);
        var secret = await crypto.DecryptAsync(payload, CancellationToken.None);

        return totp.ComputeCode(secret, DateTimeOffset.UtcNow);
    }

    private sealed record LoginDto(string AccessToken, string RefreshToken);
    private sealed record MfaChallengeDto(string Error, string? MfaChallengeToken);
}
