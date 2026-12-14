using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using ForgeVault.Api.Endpoints;
using ForgeVault.Application.Auth;
using ForgeVault.Application.Security;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using ForgeVault.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeVault.Api.IntegrationTests;

public sealed class CaptureLinkEndpointsTests(IsolatedWebApplicationFactory factory)
    : IClassFixture<IsolatedWebApplicationFactory>
{
    [Fact]
    public async Task CaptureLink_OneTimeFlow_EncryptsAtRest_BlocksReplay_AndNeverLeaksValue()
    {
        var (ownerClient, ownerId) = await CreateAuthenticatedClientAsync();
        var (outsiderClient, _) = await CreateAuthenticatedClientAsync();
        var anonClient = factory.CreateClient();

        var orgResp = await ownerClient.PostAsJsonAsync("/api/v1/organizations", new
        {
            name = $"muse-{Guid.NewGuid():N}",
            slug = $"muse-{Guid.NewGuid():N}",
        });
        Assert.Equal(HttpStatusCode.Created, orgResp.StatusCode);
        var org = await orgResp.Content.ReadFromJsonAsync<IdResponse>();
        await GrantRoleAsync(ownerId, Role.ProjectAdmin, RoleScopeType.Organization, org!.Id);

        var projResp = await ownerClient.PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/projects",
            new { name = "Lia", slug = "lia" });
        Assert.Equal(HttpStatusCode.Created, projResp.StatusCode);
        var proj = await projResp.Content.ReadFromJsonAsync<IdResponse>();

        var envResp = await ownerClient.PostAsJsonAsync(
            $"/api/v1/projects/{proj!.Id}/environments",
            new { name = "Shared", slug = "shared" });
        Assert.Equal(HttpStatusCode.Created, envResp.StatusCode);
        var env = await envResp.Content.ReadFromJsonAsync<IdResponse>();

        // 1. Outsider without SecretWrite CANNOT create capture links
        var forbiddenResp = await outsiderClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env!.Id,
            secretName = "GROQ_TESTE_API_KEY",
            secretType = "ApiKey",
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // 2. Authorized caller creates one-time capture link
        var createResp = await ownerClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env.Id,
            secretName = "GROQ_TESTE_API_KEY",
            secretType = "ApiKey",
            provider = "groq",
            ttlSeconds = 300,
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<CreateCaptureLinkResult>();
        Assert.NotNull(created);
        Assert.Contains("/capture/fv_cap_", created!.CaptureUrl);

        var rawToken = created.CaptureUrl.Split("/capture/")[1];

        // 3. Status before submit is pending (and outsider gets 403)
        var statusBefore = await ownerClient.GetFromJsonAsync<CaptureLinkStatusResult>(
            $"/api/v1/capture-links/{created.CaptureId}/status");
        Assert.Equal("pending", statusBefore!.Status);
        Assert.Null(statusBefore.SecretId);

        var outsiderStatus = await outsiderClient.GetAsync($"/api/v1/capture-links/{created.CaptureId}/status");
        Assert.Equal(HttpStatusCode.Forbidden, outsiderStatus.StatusCode);

        // 4. Anonymous browser loads public metadata (no-store + no-referrer headers)
        var metaResp = await anonClient.GetAsync($"/api/v1/capture-links/{rawToken}");
        Assert.Equal(HttpStatusCode.OK, metaResp.StatusCode);
        Assert.Contains("no-store", metaResp.Headers.CacheControl?.ToString() ?? string.Empty);
        var meta = await metaResp.Content.ReadFromJsonAsync<PublicCaptureLinkMetadataResponse>();
        Assert.Equal("GROQ_TESTE_API_KEY", meta!.SecretName);
        Assert.Equal("Shared", meta.EnvironmentName);

        // 5. Anonymous browser submits secret value — response never echoes the value
        const string secretValue = "gsk_super_secret_capture_test_value_12345";
        var submitResp = await anonClient.PostAsJsonAsync(
            $"/api/v1/capture-links/{rawToken}/submit",
            new { value = secretValue });
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);
        var submitRaw = await submitResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretValue, submitRaw);
        Assert.DoesNotContain(rawToken, submitRaw);

        var submitted = await submitResp.Content.ReadFromJsonAsync<SubmitCaptureLinkResponse>();
        Assert.Equal("completed", submitted!.Status);
        Assert.Equal("GROQ_TESTE_API_KEY", submitted.SecretName);
        Assert.Equal(1, submitted.Version);

        // 6. Replay MUST fail with 410 Gone (both GET metadata and POST submit)
        var replayMeta = await anonClient.GetAsync($"/api/v1/capture-links/{rawToken}");
        Assert.Equal(HttpStatusCode.Gone, replayMeta.StatusCode);
        var replaySubmit = await anonClient.PostAsJsonAsync(
            $"/api/v1/capture-links/{rawToken}/submit",
            new { value = "gsk_attacker_overwrite" });
        Assert.Equal(HttpStatusCode.Gone, replaySubmit.StatusCode);

        // 7. Status after submit returns completed + secretId
        var statusAfter = await ownerClient.GetFromJsonAsync<CaptureLinkStatusResult>(
            $"/api/v1/capture-links/{created.CaptureId}/status");
        Assert.Equal("completed", statusAfter!.Status);
        Assert.Equal(submitted.SecretId, statusAfter.SecretId);

        // 8. Verify DB encryption & audit hygiene (neither plaintext nor raw token stored)
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
        var crypto = scope.ServiceProvider.GetRequiredService<IEnvelopeEncryptionService>();

        var version = await db.SecretVersions.SingleAsync(v => v.SecretId == submitted.SecretId && v.Version == 1);
        var decrypted = Encoding.UTF8.GetString(await crypto.DecryptAsync(new EncryptedPayload(
            version.Ciphertext, version.EncryptedDek, version.Nonce, version.AuthTag, version.Algorithm), CancellationToken.None));
        Assert.Equal(secretValue, decrypted);

        var storedLink = await db.SecretCaptureLinks.SingleAsync(l => l.Id == created.CaptureId);
        Assert.NotEqual(rawToken, storedLink.TokenHash);
        Assert.Equal(submitted.SecretId, storedLink.CreatedSecretId);

        var audits = await db.AuditLogs
            .Where(a => a.ResourceId == created.CaptureId || a.ResourceId == submitted.SecretId)
            .ToListAsync();
        Assert.Contains(audits, a => a.Action == "CAPTURE_LINK_CREATED");
        Assert.Contains(audits, a => a.Action == "CAPTURE_LINK_COMPLETED");
        foreach (var audit in audits)
        {
            Assert.DoesNotContain(secretValue, audit.Metadata ?? string.Empty);
            Assert.DoesNotContain(rawToken, audit.Metadata ?? string.Empty);
        }

        // 9. Duplicate creation with allowRotate=false returns 409 Conflict
        var dupResp = await ownerClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env.Id,
            secretName = "GROQ_TESTE_API_KEY",
            secretType = "ApiKey",
            allowRotate = false,
        });
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // 10. Revoked secret CANNOT be resurrected even with allowRotate=true
        var revokeResp = await ownerClient.PostAsJsonAsync($"/api/v1/secrets/{submitted.SecretId}/revoke", new { });
        Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
        var resurrectResp = await ownerClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env.Id,
            secretName = "GROQ_TESTE_API_KEY",
            secretType = "ApiKey",
            allowRotate = true,
        });
        Assert.Equal(HttpStatusCode.Conflict, resurrectResp.StatusCode);

        // 11. Expired capture link returns 410 Gone and status = "expired"
        var expCreate = await ownerClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env.Id,
            secretName = "EXPIRED_KEY",
            secretType = "ApiKey",
            ttlSeconds = 60,
        });
        Assert.Equal(HttpStatusCode.Created, expCreate.StatusCode);
        var expCreated = await expCreate.Content.ReadFromJsonAsync<CreateCaptureLinkResult>();
        var expToken = expCreated!.CaptureUrl.Split("/capture/")[1];
        await db.SecretCaptureLinks
            .Where(l => l.Id == expCreated.CaptureId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var expGet = await anonClient.GetAsync($"/api/v1/capture-links/{expToken}");
        Assert.Equal(HttpStatusCode.Gone, expGet.StatusCode);
        var expStatus = await ownerClient.GetFromJsonAsync<CaptureLinkStatusResult>(
            $"/api/v1/capture-links/{expCreated.CaptureId}/status");
        Assert.Equal("expired", expStatus!.Status);

        // 12. Oversized value (> 64 KB) is rejected with 400 Bad Request
        var sizeCreate = await ownerClient.PostAsJsonAsync("/api/v1/capture-links", new
        {
            environmentId = env.Id,
            secretName = "OVERSIZED_KEY",
            secretType = "ApiKey",
        });
        var sizeCreated = await sizeCreate.Content.ReadFromJsonAsync<CreateCaptureLinkResult>();
        var sizeToken = sizeCreated!.CaptureUrl.Split("/capture/")[1];
        var oversizedResp = await anonClient.PostAsJsonAsync(
            $"/api/v1/capture-links/{sizeToken}/submit",
            new { value = new string('A', 70_000) });
        Assert.Equal(HttpStatusCode.BadRequest, oversizedResp.StatusCode);
    }

    private async Task<(HttpClient Client, Guid UserId)> CreateAuthenticatedClientAsync()
    {
        var userId = Guid.NewGuid();
        var email = $"cap-test-{Guid.NewGuid():N}@forgevault.local";
        const string password = "TestPassword!12345";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            var now = DateTimeOffset.UtcNow;

            db.Users.Add(new User
            {
                Id = userId,
                Email = email,
                PasswordHash = hasher.Hash(password),
                CreatedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        var login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return (client, userId);
    }

    private async Task GrantRoleAsync(Guid identityId, Role role, RoleScopeType scopeType, Guid scopeId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ForgeVaultDbContext>();

        db.RoleAssignments.Add(new RoleAssignment
        {
            Id = Guid.NewGuid(),
            IdentityId = identityId,
            Role = role,
            ScopeType = scopeType,
            ScopeId = scopeId,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await db.SaveChangesAsync();
    }

    private sealed record LoginResponse(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);
    private sealed record IdResponse(Guid Id);
}
