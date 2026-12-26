using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using ForgeVault.Application.Auth;
using ForgeVault.Infrastructure.Auth;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ForgeVault.Infrastructure.Tests;

public sealed class ForgeAuthOidcServiceTests
{
    private const string Issuer = "https://forgeauth.darckware.net";
    private const string ClientId = "FORGEVAULT";
    private const string RedirectUri = "https://forgevault.darckware.net/auth/forgeauth/callback";

    private static string SignIdToken(RSA rsa, string kid, Guid sub, string nonce, string tokenUse = "id_token", string userType = "admin")
    {
        var now = DateTime.UtcNow;
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ClientId,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = kid }, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = sub.ToString("D"),
                ["nonce"] = nonce,
                ["preferred_username"] = "marcelodarck",
                ["email"] = "marcelodarck@gmail.com",
                ["role"] = "admin",
                ["user_type"] = userType,
                ["token_use"] = tokenUse,
            },
        });
    }

    private static ForgeAuthOidcService CreateService(HttpMessageHandler handler, bool enabled = true)
    {
        var oidcOpts = Options.Create(new ForgeAuthOidcOptions
        {
            Enabled = enabled,
            Issuer = Issuer,
            ClientId = ClientId,
            RedirectUri = RedirectUri,
        });
        var jwtOpts = Options.Create(new JwtOptions
        {
            SigningKey = "test-signing-key-with-at-least-64-characters-for-unit-tests-only-123456",
            Issuer = "forgevault",
            Audience = "forgevault-web",
        });
        return new ForgeAuthOidcService(
            oidcOpts,
            jwtOpts,
            () => new HttpClient(handler, disposeHandler: false),
            allowLoopbackHttp: true,
            NullLogger<ForgeAuthOidcService>.Instance);
    }

    [Fact]
    public async Task Full_Pkce_S256_And_Rs256_IdToken_Flow_Succeeds()
    {
        using var signingRsa = RSA.Create(2048);
        var pub = signingRsa.ExportParameters(false);
        const string kid = "fv-test-kid-1";
        var realJwks = JsonSerializer.Serialize(new
        {
            keys = new object[]
            {
                new { kty = "RSA", use = "enc", alg = "RS256", kid = "ignored-enc", n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!) },
                new { kty = "RSA", use = "sig", alg = "RS256", kid, n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!) },
            },
        });

        var sub = Guid.NewGuid();
        string? capturedVerifier = null;
        string? expectedNonce = null;

        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/.well-known/jwks.json")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(realJwks, Encoding.UTF8, "application/json"),
                };
            }

            if (req.RequestUri.AbsolutePath == "/api/v1/oidc/token")
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var form = HttpUtility.ParseQueryString(body);
                capturedVerifier = form["code_verifier"];
                var idToken = SignIdToken(signingRsa, kid, sub, expectedNonce!);
                var json = JsonSerializer.Serialize(new { access_token = "tok", token_type = "Bearer", expires_in = 600, id_token = idToken });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var svc = CreateService(handler);
        var start = svc.CreateAuthorizeTransaction();
        var uri = new Uri(start.AuthorizeUrl);
        var qs = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("FORGEVAULT", qs["client_id"]);
        Assert.Equal("S256", qs["code_challenge_method"]);
        expectedNonce = qs["nonce"];

        var verified = await svc.ExchangeCodeAndVerifyAsync(
            code: new string('a', 43),
            state: qs["state"]!,
            txCookie: start.TransactionCookieValue,
            CancellationToken.None);

        Assert.Equal(sub, verified.IdentityId);
        Assert.Equal("marcelodarck", verified.Username);
        Assert.NotNull(capturedVerifier);
        var expectedChallenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(capturedVerifier!)));
        Assert.Equal(qs["code_challenge"], expectedChallenge);
    }

    [Fact]
    public async Task Rejects_State_Mismatch_Nonce_Mismatch_Wrong_TokenUse_And_Agent()
    {
        using var signingRsa = RSA.Create(2048);
        var pub = signingRsa.ExportParameters(false);
        const string kid = "fv-sec-kid";
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new object[]
            {
                new { kty = "RSA", use = "sig", alg = "RS256", kid, n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!) },
            },
        });

        var mode = "nonce_mismatch";
        var sub = Guid.NewGuid();
        string? expectedNonce = null;

        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/.well-known/jwks.json")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(jwks, Encoding.UTF8, "application/json"),
                };
            }

            var idToken = mode switch
            {
                "nonce_mismatch" => SignIdToken(signingRsa, kid, sub, "tampered-nonce"),
                "wrong_token_use" => SignIdToken(signingRsa, kid, sub, expectedNonce!, tokenUse: "access_token"),
                "agent" => SignIdToken(signingRsa, kid, sub, expectedNonce!, userType: "agent"),
                _ => SignIdToken(signingRsa, kid, sub, expectedNonce!),
            };
            var json = JsonSerializer.Serialize(new { access_token = "tok", token_type = "Bearer", expires_in = 600, id_token = idToken });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        var svc = CreateService(handler);

        // 1) State mismatch -> 400
        var start1 = svc.CreateAuthorizeTransaction();
        var ex1 = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('a', 43), "wrong-state-1234", start1.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(400, ex1.StatusCode);

        // 2) Nonce mismatch -> 401
        var start2 = svc.CreateAuthorizeTransaction();
        var qs2 = HttpUtility.ParseQueryString(new Uri(start2.AuthorizeUrl).Query);
        expectedNonce = qs2["nonce"];
        mode = "nonce_mismatch";
        var ex2 = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('b', 43), qs2["state"]!, start2.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, ex2.StatusCode);

        // 3) Wrong token_use -> 401
        mode = "wrong_token_use";
        var ex3 = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('c', 43), qs2["state"]!, start2.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, ex3.StatusCode);

        // 4) Agent user_type -> 403
        mode = "agent";
        var ex4 = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('d', 43), qs2["state"]!, start2.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(403, ex4.StatusCode);
    }

    [Fact]
    public async Task Rejects_Hs256_AzpMismatch_EmptySub_NonHttpsProd_And_Enforces_JwksCooldown()
    {
        // 1) Non-HTTPS issuer rejected when allowLoopbackHttp is false (Production)
        var prodSvc = new ForgeAuthOidcService(
            Options.Create(new ForgeAuthOidcOptions
            {
                Enabled = true,
                Issuer = "http://127.0.0.1:5085",
                ClientId = ClientId,
                RedirectUri = RedirectUri,
            }),
            Options.Create(new JwtOptions
            {
                SigningKey = "test-signing-key-with-at-least-64-characters-for-unit-tests-only-123456",
                Issuer = "forgevault",
                Audience = "forgevault-web",
            }),
            () => new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)), disposeHandler: false),
            allowLoopbackHttp: false,
            NullLogger<ForgeAuthOidcService>.Instance);
        Assert.False(prodSvc.IsEnabled);

        using var signingRsa = RSA.Create(2048);
        var pub = signingRsa.ExportParameters(false);
        const string kid = "fv-edge-kid";
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new object[]
            {
                new { kty = "RSA", use = "sig", alg = "RS256", kid, n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!) },
            },
        });

        int jwksCalls = 0;
        string? currentToken = null;
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/.well-known/jwks.json")
            {
                jwksCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(jwks, Encoding.UTF8, "application/json"),
                };
            }

            var json = JsonSerializer.Serialize(new { access_token = "tok", token_type = "Bearer", expires_in = 600, id_token = currentToken });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        var svc = CreateService(handler);
        var start = svc.CreateAuthorizeTransaction();
        var qs = HttpUtility.ParseQueryString(new Uri(start.AuthorizeUrl).Query);
        var nonce = qs["nonce"]!;
        var state = qs["state"]!;
        var jwtHandler = new JsonWebTokenHandler { MapInboundClaims = false };
        var now = DateTime.UtcNow;

        // 2) HS256 algorithm confusion -> 401
        var hsKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-symmetric-key-with-plenty-of-length-1234567890"));
        currentToken = jwtHandler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ClientId,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(hsKey, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = Guid.NewGuid().ToString("D"),
                ["nonce"] = nonce,
                ["token_use"] = "id_token",
            },
        });
        var exHs = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('e', 43), state, start.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, exHs.StatusCode);

        // 3) azp mismatch on single-audience token -> 401
        currentToken = jwtHandler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = ClientId,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(signingRsa) { KeyId = kid }, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = Guid.NewGuid().ToString("D"),
                ["nonce"] = nonce,
                ["azp"] = "OTHER_CLIENT",
                ["token_use"] = "id_token",
            },
        });
        var exAzp = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('f', 43), state, start.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, exAzp.StatusCode);

        // 4) Guid.Empty sub -> 401
        currentToken = SignIdToken(signingRsa, kid, Guid.Empty, nonce);
        var exEmpty = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('g', 43), state, start.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, exEmpty.StatusCode);

        // 5) Unknown kid triggers cooldown (no extra JWKS HTTP hit inside 15s window)
        var callsBeforeUnknownKid = jwksCalls;
        currentToken = SignIdToken(signingRsa, "unknown-kid-999", Guid.NewGuid(), nonce);
        var exKid = await Assert.ThrowsAsync<ForgeAuthOidcException>(() =>
            svc.ExchangeCodeAndVerifyAsync(new string('h', 43), state, start.TransactionCookieValue, CancellationToken.None));
        Assert.Equal(401, exKid.StatusCode);
        Assert.Equal(callsBeforeUnknownKid, jwksCalls);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
