using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ForgeVault.Application.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ForgeVault.Infrastructure.Auth;

/// <summary>
/// ForgeAuth OIDC client (Authorization Code + PKCE S256 + RS256 JWKS).
/// Security controls:
/// - Domain-separated HMAC-SHA256 signing key for the short-lived HttpOnly tx cookie (distinct from JWT signing key).
/// - Strict HTTPS validation outside Development/Testing (no userinfo, query, or fragment).
/// - Single-flight JWKS cache (5 min TTL) with 15s cooldown on unknown kid and strict kty=RSA / use=sig / alg=RS256 filtering.
/// - RS256 pinning, required exp/iat/sub, iss/aud/azp/token_use/nonce/user_type validation, AllowAutoRedirect=false.
/// </summary>
public sealed class ForgeAuthOidcService : IForgeAuthOidcService
{
    public const string TxCookieName = "forgevault_oidc_tx";
    public const string TxPurpose = "forgevault_oidc_tx";
    public const int TxTtlSeconds = 300;
    public const string HttpClientName = "forgeauth-oidc";

    private static readonly TimeSpan JwksTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan JwksRefreshCooldown = TimeSpan.FromSeconds(15);

    private sealed record JwksCacheEntry(
        string Issuer,
        DateTimeOffset ExpiresAt,
        Dictionary<string, SecurityKey> Keys);

    private readonly IOptions<ForgeAuthOidcOptions> _oidcOptions;
    private readonly IOptions<JwtOptions> _jwtOptions;
    private readonly Func<HttpClient> _httpClientFactory;
    private readonly bool _allowLoopbackHttp;
    private readonly ILogger<ForgeAuthOidcService> _logger;
    private readonly JsonWebTokenHandler _jwtHandler = new() { MapInboundClaims = false };

    private readonly SemaphoreSlim _jwksLock = new(1, 1);
    private volatile JwksCacheEntry? _jwksCache;
    private DateTimeOffset _jwksLastRefreshAt = DateTimeOffset.MinValue;

    public ForgeAuthOidcService(
        IOptions<ForgeAuthOidcOptions> oidcOptions,
        IOptions<JwtOptions> jwtOptions,
        Func<HttpClient> httpClientFactory,
        bool allowLoopbackHttp,
        ILogger<ForgeAuthOidcService> logger)
    {
        _oidcOptions = oidcOptions;
        _jwtOptions = jwtOptions;
        _httpClientFactory = httpClientFactory;
        _allowLoopbackHttp = allowLoopbackHttp;
        _logger = logger;
    }

    public bool IsEnabled => _oidcOptions.Value.Enabled && TryValidateConfig(out _, out _, out _);

    public string? ConfiguredIssuer =>
        _oidcOptions.Value.Enabled && TryValidateConfig(out var issuer, out _, out _) ? issuer : null;

    public string ExpectedAppOrigin
    {
        get
        {
            var (_, _, redirectUri) = ValidateConfigOrThrow();
            var uri = new Uri(redirectUri, UriKind.Absolute);
            return $"{uri.Scheme}://{uri.Authority}".ToLowerInvariant();
        }
    }

    public ForgeAuthAuthorizeStart CreateAuthorizeTransaction()
    {
        var (issuer, clientId, redirectUri) = ValidateConfigOrThrow();

        var state = RandomBase64Url(32);
        var nonce = RandomBase64Url(32);
        var codeVerifier = RandomBase64Url(48);
        var codeChallenge = ComputePkceS256(codeVerifier);

        var now = DateTimeOffset.UtcNow;
        var txKey = new SymmetricSecurityKey(DeriveTxSigningKey());
        var txDescriptor = new SecurityTokenDescriptor
        {
            Claims = new Dictionary<string, object>
            {
                ["purpose"] = TxPurpose,
                ["state"] = state,
                ["nonce"] = nonce,
                ["code_verifier"] = codeVerifier
            },
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddSeconds(TxTtlSeconds).UtcDateTime,
            SigningCredentials = new SigningCredentials(txKey, SecurityAlgorithms.HmacSha256)
        };
        var txToken = _jwtHandler.CreateToken(txDescriptor);

        var query = string.Join("&", new[]
        {
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            "response_type=code",
            $"scope={Uri.EscapeDataString("openid profile email")}",
            $"state={Uri.EscapeDataString(state)}",
            $"nonce={Uri.EscapeDataString(nonce)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            "code_challenge_method=S256"
        });

        return new ForgeAuthAuthorizeStart($"{issuer}/oauth/authorize?{query}", txToken);
    }

    public async Task<VerifiedForgeAuthIdentity> ExchangeCodeAndVerifyAsync(
        string code,
        string state,
        string? txCookie,
        CancellationToken ct)
    {
        var (issuer, clientId, redirectUri) = ValidateConfigOrThrow();

        if (string.IsNullOrWhiteSpace(txCookie))
        {
            throw new ForgeAuthOidcException("oidc_tx_missing", "Sessão de autenticação SSO expirada ou ausente.", 400);
        }

        var txValidation = await _jwtHandler.ValidateTokenAsync(txCookie, new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(DeriveTxSigningKey()),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromSeconds(15)
        });

        if (!txValidation.IsValid || txValidation.Claims is null ||
            !txValidation.Claims.TryGetValue("purpose", out var purposeObj) ||
            !string.Equals(purposeObj?.ToString(), TxPurpose, StringComparison.Ordinal) ||
            !txValidation.Claims.TryGetValue("state", out var expectedStateObj) ||
            !txValidation.Claims.TryGetValue("nonce", out var expectedNonceObj) ||
            !txValidation.Claims.TryGetValue("code_verifier", out var verifierObj))
        {
            throw new ForgeAuthOidcException("oidc_tx_invalid", "Transação de autenticação SSO inválida ou expirada.", 400);
        }

        var expectedState = expectedStateObj?.ToString() ?? string.Empty;
        var expectedNonce = expectedNonceObj?.ToString() ?? string.Empty;
        var codeVerifier = verifierObj?.ToString() ?? string.Empty;

        if (string.IsNullOrEmpty(expectedState) || string.IsNullOrEmpty(expectedNonce) || string.IsNullOrEmpty(codeVerifier) ||
            string.IsNullOrWhiteSpace(code) || code.Length > 256 ||
            string.IsNullOrWhiteSpace(state) || !FixedTimeEquals(state, expectedState))
        {
            throw new ForgeAuthOidcException("oidc_state_mismatch", "Falha na validação anti-CSRF (state) do login SSO.", 400);
        }

        using var http = _httpClientFactory();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier
        });

        HttpResponseMessage tokenResp;
        try
        {
            tokenResp = await http.PostAsync($"{issuer}/api/v1/oidc/token", form, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("ForgeAuth token endpoint unreachable: {Error}", ex.GetType().Name);
            throw new ForgeAuthOidcException("oidc_provider_unreachable", "ForgeAuth indisponível durante a validação do login.", 502);
        }

        using (tokenResp)
        {
            if (!tokenResp.IsSuccessStatusCode)
            {
                throw new ForgeAuthOidcException("oidc_token_exchange_failed", "Código de autorização inválido, expirado ou já utilizado.", 401);
            }

            string idToken;
            try
            {
                using var doc = await JsonDocument.ParseAsync(await tokenResp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("id_token", out var idTokenEl) ||
                    idTokenEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(idTokenEl.GetString()))
                {
                    throw new ForgeAuthOidcException("oidc_missing_id_token", "ForgeAuth não retornou id_token.", 502);
                }

                idToken = idTokenEl.GetString()!;
            }
            catch (JsonException)
            {
                throw new ForgeAuthOidcException("oidc_invalid_response", "Resposta inválida do ForgeAuth.", 502);
            }

            JsonWebToken parsed;
            try
            {
                parsed = _jwtHandler.ReadJsonWebToken(idToken);
            }
            catch (Exception)
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Formato do id_token inválido.", 401);
            }

            if (!string.Equals(parsed.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(parsed.Kid))
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Algoritmo ou kid do id_token inválido.", 401);
            }

            var signingKey = await ResolveSigningKeyAsync(issuer, parsed.Kid, ct);
            var idValidation = await _jwtHandler.ValidateTokenAsync(idToken, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = clientId,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = signingKey,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            });

            if (!idValidation.IsValid || idValidation.Claims is null)
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Assinatura ou validade do id_token inválida.", 401);
            }

            if (!idValidation.Claims.TryGetValue(JwtRegisteredClaimNames.Iat, out _) ||
                !idValidation.Claims.TryGetValue(JwtRegisteredClaimNames.Sub, out var subObj))
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Claims obrigatórias ausentes no id_token.", 401);
            }

            if (!idValidation.Claims.TryGetValue("token_use", out var tokenUseObj) ||
                !string.Equals(tokenUseObj?.ToString(), "id_token", StringComparison.Ordinal))
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Tipo de token inválido.", 401);
            }

            // OIDC Core §3.1.3.7 steps 4-5: if multiple audiences exist, azp is required; if azp is present at all, it must equal clientId.
            var audiences = parsed.Audiences.ToList();
            var hasAzp = idValidation.Claims.TryGetValue("azp", out var azpObj) && !string.IsNullOrWhiteSpace(azpObj?.ToString());
            if ((audiences.Count > 1 && !hasAzp) ||
                (hasAzp && !string.Equals(azpObj?.ToString(), clientId, StringComparison.Ordinal)))
            {
                throw new ForgeAuthOidcException("oidc_invalid_id_token", "Authorized party (azp) incompatível.", 401);
            }

            if (idValidation.Claims.TryGetValue("user_type", out var userTypeObj) &&
                string.Equals(userTypeObj?.ToString()?.Trim(), "agent", StringComparison.OrdinalIgnoreCase))
            {
                throw new ForgeAuthOidcException("oidc_agent_forbidden", "Contas de agente não podem autenticar via SSO humano.", 403);
            }

            if (!idValidation.Claims.TryGetValue(JwtRegisteredClaimNames.Nonce, out var nonceObj) ||
                !FixedTimeEquals(nonceObj?.ToString() ?? string.Empty, expectedNonce))
            {
                throw new ForgeAuthOidcException("oidc_nonce_mismatch", "Falha na validação de nonce do login SSO.", 401);
            }

            if (!Guid.TryParse(subObj?.ToString(), out var identityId) || identityId == Guid.Empty)
            {
                throw new ForgeAuthOidcException("oidc_invalid_sub", "Identificador de identidade OIDC inválido.", 401);
            }

            var username = idValidation.Claims.TryGetValue("preferred_username", out var uObj) ? uObj?.ToString() : null;
            var email = idValidation.Claims.TryGetValue("email", out var eObj) ? eObj?.ToString() : null;
            var role = idValidation.Claims.TryGetValue("role", out var rObj) ? rObj?.ToString() : null;
            return new VerifiedForgeAuthIdentity(identityId, username, email, role);
        }
    }

    private async Task<SecurityKey> ResolveSigningKeyAsync(string issuer, string kid, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = _jwksCache;
        if (snapshot is not null && snapshot.Issuer == issuer && now < snapshot.ExpiresAt && snapshot.Keys.TryGetValue(kid, out var cached))
        {
            return cached;
        }

        await _jwksLock.WaitAsync(ct);
        try
        {
            now = DateTimeOffset.UtcNow;
            snapshot = _jwksCache;
            if (snapshot is not null && snapshot.Issuer == issuer && now < snapshot.ExpiresAt && snapshot.Keys.TryGetValue(kid, out cached))
            {
                return cached;
            }

            var canRefresh = snapshot is null || snapshot.Issuer != issuer || now >= snapshot.ExpiresAt || (now - _jwksLastRefreshAt) >= JwksRefreshCooldown;
            if (!canRefresh)
            {
                throw new ForgeAuthOidcException("oidc_unknown_kid", "Chave de assinatura do ForgeAuth não reconhecida.", 401);
            }

            using var http = _httpClientFactory();
            HttpResponseMessage resp;
            try
            {
                resp = await http.GetAsync($"{issuer}/.well-known/jwks.json", ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new ForgeAuthOidcException("oidc_provider_unreachable", "Não foi possível consultar as chaves públicas do ForgeAuth.", 502);
            }

            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                {
                    throw new ForgeAuthOidcException("oidc_jwks_failed", "Falha ao obter JWKS do ForgeAuth.", 502);
                }

                string raw;
                try
                {
                    raw = await resp.Content.ReadAsStringAsync(ct);
                    var keySet = new JsonWebKeySet(raw);
                    var next = new Dictionary<string, SecurityKey>(StringComparer.Ordinal);
                    foreach (var key in keySet.Keys)
                    {
                        if (!string.IsNullOrWhiteSpace(key.Kid) &&
                            string.Equals(key.Kty, JsonWebAlgorithmsKeyTypes.RSA, StringComparison.Ordinal) &&
                            (string.IsNullOrEmpty(key.Use) || string.Equals(key.Use, "sig", StringComparison.Ordinal)) &&
                            (string.IsNullOrEmpty(key.Alg) || string.Equals(key.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal)))
                        {
                            next[key.Kid] = key;
                        }
                    }

                    if (next.Count == 0)
                    {
                        throw new ForgeAuthOidcException("oidc_jwks_empty", "JWKS do ForgeAuth sem chaves públicas válidas.", 502);
                    }

                    snapshot = new JwksCacheEntry(issuer, now.Add(JwksTtl), next);
                    _jwksCache = snapshot;
                    _jwksLastRefreshAt = now;
                }
                catch (ForgeAuthOidcException)
                {
                    throw;
                }
                catch (Exception)
                {
                    throw new ForgeAuthOidcException("oidc_jwks_invalid", "Resposta JWKS inválida do ForgeAuth.", 502);
                }
            }

            if (!snapshot.Keys.TryGetValue(kid, out var resolved))
            {
                throw new ForgeAuthOidcException("oidc_unknown_kid", "Chave de assinatura do ForgeAuth não reconhecida.", 401);
            }

            return resolved;
        }
        finally
        {
            _jwksLock.Release();
        }
    }

    private (string Issuer, string ClientId, string RedirectUri) ValidateConfigOrThrow()
    {
        if (!TryValidateConfig(out var issuer, out var clientId, out var redirectUri))
        {
            throw new ForgeAuthOidcException("oidc_misconfigured", "Configuração OIDC do ForgeAuth inválida ou incompleta.", 503);
        }

        return (issuer, clientId, redirectUri);
    }

    private bool TryValidateConfig(out string issuer, out string clientId, out string redirectUri)
    {
        var opts = _oidcOptions.Value;
        issuer = (opts.Issuer ?? string.Empty).Trim().TrimEnd('/');
        clientId = (opts.ClientId ?? string.Empty).Trim();
        redirectUri = (opts.RedirectUri ?? string.Empty).Trim();

        return !string.IsNullOrWhiteSpace(clientId) &&
               IsAllowedUrl(issuer) &&
               IsAllowedUrl(redirectUri);
    }

    private bool IsAllowedUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return _allowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
    }

    private byte[] DeriveTxSigningKey()
    {
        var raw = $"forgevault:oidc_tx:v1:{_jwtOptions.Value.SigningKey}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(raw));
    }

    private static string RandomBase64Url(int byteCount) =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(byteCount));

    private static string ComputePkceS256(string verifier) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static bool FixedTimeEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
