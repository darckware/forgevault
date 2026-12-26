using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using ForgeVault.Application.Auth;
using ForgeVault.Application.Security;
using ForgeVault.Domain.Entities;
using ForgeVault.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ForgeVault.Infrastructure.Auth;

/// <summary>
/// Resolves ForgeVault's own reCAPTCHA v2 keys directly from the encrypted vault
/// (default: project <c>forgevault</c> / environment <c>Production</c>), falling back to
/// <see cref="RecaptchaOptions"/> only when those secrets are not yet stored in the vault.
/// Eliminates the need to keep application reCAPTCHA keys in plaintext <c>.env</c> files.
/// </summary>
public sealed class VaultRecaptchaConfigProvider(
    ForgeVaultDbContext db,
    IEnvelopeEncryptionService crypto,
    IOptions<RecaptchaOptions> options,
    ILogger<VaultRecaptchaConfigProvider> logger)
    : IRecaptchaConfigProvider
{
    public async Task<RecaptchaResolvedConfig> ResolveAsync(CancellationToken ct)
    {
        var opts = options.Value;
        var orgSlug = opts.VaultOrganizationSlug.Trim();
        var projectSlug = opts.VaultProjectSlug.Trim();
        var envName = opts.VaultEnvironmentName.Trim();
        var secretKeyName = opts.SecretKeyName.Trim();
        var siteKeyName = opts.SiteKeyName.Trim();

        string? vaultSecret = null;
        string? vaultSite = null;

        if (orgSlug.Length > 0 && projectSlug.Length > 0 && Enum.TryParse<EnvironmentKind>(envName, ignoreCase: true, out var targetEnv))
        {
            var now = DateTimeOffset.UtcNow;
            var names = new[] { secretKeyName, siteKeyName };
            var rows = await db.Secrets
                .AsNoTracking()
                .Where(s =>
                    s.Status == SecretStatus.Active &&
                    (s.ExpiresAt == null || s.ExpiresAt > now) &&
                    s.Environment != null &&
                    s.Environment.Name == targetEnv &&
                    s.Environment.Project != null &&
                    s.Environment.Project.Slug == projectSlug &&
                    s.Environment.Project.Organization != null &&
                    s.Environment.Project.Organization.Slug == orgSlug &&
                    names.Contains(s.Name))
                .Select(s => new
                {
                    s.Name,
                    Version = s.Versions
                        .Where(v => v.Version == s.CurrentVersion)
                        .Select(v => new { v.Ciphertext, v.EncryptedDek, v.Nonce, v.AuthTag, v.Algorithm })
                        .FirstOrDefault(),
                })
                .ToListAsync(ct);

            foreach (var row in rows)
            {
                if (row.Version is null)
                {
                    continue;
                }

                var payload = new EncryptedPayload(
                    row.Version.Ciphertext,
                    row.Version.EncryptedDek,
                    row.Version.Nonce,
                    row.Version.AuthTag,
                    row.Version.Algorithm);

                byte[]? plaintext = null;
                try
                {
                    plaintext = await crypto.DecryptAsync(payload, ct);
                    var value = Encoding.UTF8.GetString(plaintext).Trim();
                    if (string.Equals(row.Name, secretKeyName, StringComparison.Ordinal))
                    {
                        vaultSecret = value;
                    }
                    else if (string.Equals(row.Name, siteKeyName, StringComparison.Ordinal))
                    {
                        vaultSite = value;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Failed to decrypt vault reCAPTCHA key '{KeyName}': {ErrorType}", row.Name, ex.GetType().Name);
                    throw;
                }
                finally
                {
                    if (plaintext is not null)
                    {
                        CryptographicOperations.ZeroMemory(plaintext);
                    }
                }
            }
        }

        var resolvedSecret = !string.IsNullOrWhiteSpace(vaultSecret)
            ? vaultSecret
            : opts.SecretKey.Trim();
        var resolvedSite = !string.IsNullOrWhiteSpace(vaultSite)
            ? vaultSite
            : opts.SiteKey.Trim();

        return new RecaptchaResolvedConfig(resolvedSecret, resolvedSite);
    }
}

// Google reCAPTCHA v2 server-side verification for the login screen — resolves the secret key
// from ForgeVault's encrypted store first (with RecaptchaOptions as bootstrap fallback).
public sealed class RecaptchaVerifier(
    HttpClient httpClient,
    IRecaptchaConfigProvider configProvider,
    ILogger<RecaptchaVerifier> logger)
    : IRecaptchaVerifier
{
    public async Task<bool> VerifyAsync(string? token, CancellationToken ct)
    {
        var cfg = await configProvider.ResolveAsync(ct);
        var secret = cfg.SecretKey.Trim();
        if (secret.Length == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var response = await httpClient.PostAsync(
                "https://www.google.com/recaptcha/api/siteverify",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["secret"] = secret, ["response"] = token }),
                ct);

            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            var result = await response.Content.ReadFromJsonAsync<RecaptchaSiteVerifyResponse>(cancellationToken: ct);
            return result?.Success ?? false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "reCAPTCHA verification request failed");
            return false;
        }
    }

    private sealed record RecaptchaSiteVerifyResponse([property: JsonPropertyName("success")] bool Success);
}
