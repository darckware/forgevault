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

    [Fact]
    public async Task ForgeAuthSso_AccountLinking_MfaPreservation_And_HttpBoundaryHardening()
    {
        var humanIdentityId = Guid.NewGuid();
        var agentIdentityId = Guid.NewGuid();
        var liaIdentityId = Guid.NewGuid();
        var inactiveIdentityId = Guid.NewGuid();
        var unlinkedIdentityId = Guid.NewGuid();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTimeOffset.UtcNow;

            var existingLia = await db.Users.SingleOrDefaultAsync(u => u.Username == "lia-agente");
            if (existingLia is not null)
            {
                existingLia.ForgeAuthIdentityId = liaIdentityId;
                existingLia.IsActive = true;
                existingLia.UpdatedAt = now;
            }
            else
            {
                db.Users.Add(new ForgeVault.Domain.Entities.User
                {
                    Id = Guid.NewGuid(),
                    Username = "lia-agente",
                    PasswordHash = hasher.Hash("lia-password-123"),
                    AccessProfile = ForgeVault.Domain.Entities.UserAccessProfile.User,
                    IsActive = true,
                    ForgeAuthIdentityId = liaIdentityId,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            db.Users.AddRange(
                new ForgeVault.Domain.Entities.User
                {
                    Id = Guid.NewGuid(),
                    Email = $"sso-human-{Guid.NewGuid():N}@example.test",
                    Username = $"sso_human_{Guid.NewGuid():N}"[..20],
                    PasswordHash = hasher.Hash("local-emergency-password-123"),
                    AccessProfile = ForgeVault.Domain.Entities.UserAccessProfile.Admin,
                    IsAdmin = true,
                    IsActive = true,
                    ForgeAuthIdentityId = humanIdentityId,
                    CreatedAt = now,
                    UpdatedAt = now,
                },
                new ForgeVault.Domain.Entities.User
                {
                    Id = Guid.NewGuid(),
                    Username = $"sso_agent_{Guid.NewGuid():N}"[..20],
                    PasswordHash = hasher.Hash("agent-password-123"),
                    AccessProfile = ForgeVault.Domain.Entities.UserAccessProfile.Agent,
                    IsActive = true,
                    ForgeAuthIdentityId = agentIdentityId,
                    CreatedAt = now,
                    UpdatedAt = now,
                },
                new ForgeVault.Domain.Entities.User
                {
                    Id = Guid.NewGuid(),
                    Email = $"sso-inactive-{Guid.NewGuid():N}@example.test",
                    PasswordHash = hasher.Hash("inactive-password-123"),
                    AccessProfile = ForgeVault.Domain.Entities.UserAccessProfile.User,
                    IsActive = false,
                    ForgeAuthIdentityId = inactiveIdentityId,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            await db.SaveChangesAsync();

            var authService = scope.ServiceProvider.GetRequiredService<IAuthService>();

            // 1) Unlinked UUID rejected
            var unlinked = Assert.IsType<AuthFailure>(await authService.LoginWithForgeAuthIdentityAsync(unlinkedIdentityId, CancellationToken.None));
            Assert.Equal("sso_unlinked", unlinked.Reason);

            // 2) Agent profile & lia-agente rejected
            var agentRes = Assert.IsType<AuthFailure>(await authService.LoginWithForgeAuthIdentityAsync(agentIdentityId, CancellationToken.None));
            Assert.Equal("sso_agent_forbidden", agentRes.Reason);
            var liaRes = Assert.IsType<AuthFailure>(await authService.LoginWithForgeAuthIdentityAsync(liaIdentityId, CancellationToken.None));
            Assert.Equal("sso_agent_forbidden", liaRes.Reason);

            // 3) Inactive user rejected
            var inactiveRes = Assert.IsType<AuthFailure>(await authService.LoginWithForgeAuthIdentityAsync(inactiveIdentityId, CancellationToken.None));
            Assert.Equal("account_disabled", inactiveRes.Reason);

            // 4) Active human receives mfa_verified=true AND preserves it across RefreshAsync
            var ok = Assert.IsType<AuthSuccess>(await authService.LoginWithForgeAuthIdentityAsync(humanIdentityId, CancellationToken.None));
            var jwtHandler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler { MapInboundClaims = false };
            var accessJwt = jwtHandler.ReadJwtToken(ok.AccessToken);
            Assert.Equal("true", accessJwt.Claims.FirstOrDefault(c => c.Type == "mfa_verified")?.Value);

            var refreshed = Assert.IsType<AuthSuccess>(await authService.RefreshAsync(ok.RefreshToken, CancellationToken.None));
            var refreshedJwt = jwtHandler.ReadJwtToken(refreshed.AccessToken);
            Assert.Equal("true", refreshedJwt.Claims.FirstOrDefault(c => c.Type == "mfa_verified")?.Value);
        }

        // 5) HTTP boundary: cross-site Sec-Fetch-Site rejected (403) + /exchange always clears cookie & sets no-store
        var client = factory.CreateClient();
        using var crossSiteStart = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/forgeauth/start");
        crossSiteStart.Headers.Add("Sec-Fetch-Site", "cross-site");
        var crossSiteResp = await client.SendAsync(crossSiteStart);
        Assert.Equal(HttpStatusCode.Forbidden, crossSiteResp.StatusCode);
        Assert.Contains("no-store", crossSiteResp.Headers.CacheControl?.ToString() ?? string.Empty);

        using var badExchange = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/forgeauth/exchange")
        {
            Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json"),
        };
        badExchange.Headers.Add("Sec-Fetch-Site", "same-origin");
        var badExchangeResp = await client.SendAsync(badExchange);
        Assert.True(
            badExchangeResp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.ServiceUnavailable,
            $"Unexpected status {badExchangeResp.StatusCode}");
        Assert.Contains("no-store", badExchangeResp.Headers.CacheControl?.ToString() ?? string.Empty);
        var setCookies = badExchangeResp.Headers.TryGetValues("Set-Cookie", out var vals) ? string.Join(";", vals) : string.Empty;
        Assert.Contains("forgevault_oidc_tx=", setCookies);
        Assert.Contains("max-age=0", setCookies.ToLowerInvariant());
    }

    [Fact]
    public async Task VaultRecaptchaConfigProvider_ResolvesEncryptedKeysFromVault_AndNeverLeaksSecret()
    {
        var slug = $"fv-rc-{Guid.NewGuid():N}"[..24];
        var ownerId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var envId = Guid.NewGuid();
        var secretKeyRowId = Guid.NewGuid();
        var siteKeyRowId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var crypto = scope.ServiceProvider.GetRequiredService<IEnvelopeEncryptionService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        db.Users.Add(new ForgeVault.Domain.Entities.User
        {
            Id = ownerId,
            Email = $"rc-owner-{Guid.NewGuid():N}@example.test",
            PasswordHash = hasher.Hash("owner-password-12345"),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Organizations.Add(new ForgeVault.Domain.Entities.Organization
        {
            Id = orgId,
            Name = $"Org {slug}",
            Slug = slug,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Projects.Add(new ForgeVault.Domain.Entities.Project
        {
            Id = projectId,
            OrganizationId = orgId,
            Name = $"Project {slug}",
            Slug = slug,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Environments.Add(new ForgeVault.Domain.Entities.Environment
        {
            Id = envId,
            ProjectId = projectId,
            Name = ForgeVault.Domain.Entities.EnvironmentKind.Production,
            Slug = "production",
            CreatedAt = now,
        });

        var encSecret = await crypto.EncryptAsync(System.Text.Encoding.UTF8.GetBytes("vault-recaptcha-secret-value"), CancellationToken.None);
        var encSite = await crypto.EncryptAsync(System.Text.Encoding.UTF8.GetBytes("6L-vault-site-key-value"), CancellationToken.None);

        db.Secrets.AddRange(
            new ForgeVault.Domain.Entities.Secret
            {
                Id = secretKeyRowId,
                EnvironmentId = envId,
                Name = "RECAPTCHA_SECRET_KEY",
                Type = ForgeVault.Domain.Entities.SecretType.ApiKey,
                OwnerId = ownerId,
                Status = ForgeVault.Domain.Entities.SecretStatus.Active,
                CurrentVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new ForgeVault.Domain.Entities.Secret
            {
                Id = siteKeyRowId,
                EnvironmentId = envId,
                Name = "RECAPTCHA_SITE_KEY",
                Type = ForgeVault.Domain.Entities.SecretType.EnvSecret,
                OwnerId = ownerId,
                Status = ForgeVault.Domain.Entities.SecretStatus.Active,
                CurrentVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
            });
        db.SecretVersions.AddRange(
            new ForgeVault.Domain.Entities.SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = secretKeyRowId,
                Version = 1,
                Ciphertext = encSecret.Ciphertext,
                EncryptedDek = encSecret.EncryptedDek,
                Nonce = encSecret.Nonce,
                AuthTag = encSecret.AuthTag,
                Algorithm = encSecret.Algorithm,
                CreatedBy = ownerId,
                CreatedAt = now,
            },
            new ForgeVault.Domain.Entities.SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = siteKeyRowId,
                Version = 1,
                Ciphertext = encSite.Ciphertext,
                EncryptedDek = encSite.EncryptedDek,
                Nonce = encSite.Nonce,
                AuthTag = encSite.AuthTag,
                Algorithm = encSite.Algorithm,
                CreatedBy = ownerId,
                CreatedAt = now,
            });
        // Cross-tenant poisoning attempt: another org with the exact same project slug + secret names
        var rogueOrgId = Guid.NewGuid();
        var rogueProjectId = Guid.NewGuid();
        var rogueEnvId = Guid.NewGuid();
        var rogueSecretId = Guid.NewGuid();
        var rogueSiteId = Guid.NewGuid();
        var rogueEncSecret = await crypto.EncryptAsync(System.Text.Encoding.UTF8.GetBytes("rogue-attacker-secret"), CancellationToken.None);
        var rogueEncSite = await crypto.EncryptAsync(System.Text.Encoding.UTF8.GetBytes("6L-rogue-attacker-site"), CancellationToken.None);

        db.Organizations.Add(new ForgeVault.Domain.Entities.Organization
        {
            Id = rogueOrgId,
            Name = $"Rogue {slug}",
            Slug = $"rogue-{slug}",
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Projects.Add(new ForgeVault.Domain.Entities.Project
        {
            Id = rogueProjectId,
            OrganizationId = rogueOrgId,
            Name = $"Rogue Project {slug}",
            Slug = slug,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Environments.Add(new ForgeVault.Domain.Entities.Environment
        {
            Id = rogueEnvId,
            ProjectId = rogueProjectId,
            Name = ForgeVault.Domain.Entities.EnvironmentKind.Production,
            Slug = "production",
            CreatedAt = now,
        });
        db.Secrets.AddRange(
            new ForgeVault.Domain.Entities.Secret
            {
                Id = rogueSecretId,
                EnvironmentId = rogueEnvId,
                Name = "RECAPTCHA_SECRET_KEY",
                Type = ForgeVault.Domain.Entities.SecretType.ApiKey,
                OwnerId = ownerId,
                Status = ForgeVault.Domain.Entities.SecretStatus.Active,
                CurrentVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
            },
            new ForgeVault.Domain.Entities.Secret
            {
                Id = rogueSiteId,
                EnvironmentId = rogueEnvId,
                Name = "RECAPTCHA_SITE_KEY",
                Type = ForgeVault.Domain.Entities.SecretType.EnvSecret,
                OwnerId = ownerId,
                Status = ForgeVault.Domain.Entities.SecretStatus.Active,
                CurrentVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
            });
        db.SecretVersions.AddRange(
            new ForgeVault.Domain.Entities.SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = rogueSecretId,
                Version = 1,
                Ciphertext = rogueEncSecret.Ciphertext,
                EncryptedDek = rogueEncSecret.EncryptedDek,
                Nonce = rogueEncSecret.Nonce,
                AuthTag = rogueEncSecret.AuthTag,
                Algorithm = rogueEncSecret.Algorithm,
                CreatedBy = ownerId,
                CreatedAt = now,
            },
            new ForgeVault.Domain.Entities.SecretVersion
            {
                Id = Guid.NewGuid(),
                SecretId = rogueSiteId,
                Version = 1,
                Ciphertext = rogueEncSite.Ciphertext,
                EncryptedDek = rogueEncSite.EncryptedDek,
                Nonce = rogueEncSite.Nonce,
                AuthTag = rogueEncSite.AuthTag,
                Algorithm = rogueEncSite.Algorithm,
                CreatedBy = ownerId,
                CreatedAt = now,
            });
        await db.SaveChangesAsync();

        var provider = new ForgeVault.Infrastructure.Auth.VaultRecaptchaConfigProvider(
            db,
            crypto,
            Microsoft.Extensions.Options.Options.Create(new ForgeVault.Infrastructure.Auth.RecaptchaOptions
            {
                VaultOrganizationSlug = slug,
                VaultProjectSlug = slug,
                VaultEnvironmentName = "Production",
                SecretKey = "env-fallback-should-lose",
                SiteKey = "env-site-should-lose",
            }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ForgeVault.Infrastructure.Auth.VaultRecaptchaConfigProvider>.Instance);

        var resolved = await provider.ResolveAsync(CancellationToken.None);
        Assert.Equal("vault-recaptcha-secret-value", resolved.SecretKey);
        Assert.Equal("6L-vault-site-key-value", resolved.SiteKey);

        // Unmatched org slug must ignore both orgs and fall back cleanly (never leaking another org's secret)
        var unmatchedProvider = new ForgeVault.Infrastructure.Auth.VaultRecaptchaConfigProvider(
            db,
            crypto,
            Microsoft.Extensions.Options.Options.Create(new ForgeVault.Infrastructure.Auth.RecaptchaOptions
            {
                VaultOrganizationSlug = "nonexistent-org",
                VaultProjectSlug = slug,
                VaultEnvironmentName = "Production",
                SecretKey = "fallback-only",
                SiteKey = "fallback-site",
            }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ForgeVault.Infrastructure.Auth.VaultRecaptchaConfigProvider>.Instance);

        var unmatchedResolved = await unmatchedProvider.ResolveAsync(CancellationToken.None);
        Assert.Equal("fallback-only", unmatchedResolved.SecretKey);
        Assert.Equal("fallback-site", unmatchedResolved.SiteKey);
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
