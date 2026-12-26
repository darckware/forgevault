namespace ForgeVault.Application.Auth;

public sealed class ForgeAuthOidcOptions
{
    public const string SectionName = "Auth:ForgeAuth";

    public bool Enabled { get; set; }
    public string Issuer { get; set; } = "https://forgeauth.darckware.net";
    public string ClientId { get; set; } = "FORGEVAULT";
    public string RedirectUri { get; set; } = "https://forgevault.darckware.net/auth/forgeauth/callback";
}

public sealed record ForgeAuthAuthorizeStart(string AuthorizeUrl, string TransactionCookieValue);

public sealed record VerifiedForgeAuthIdentity(
    Guid IdentityId,
    string? Username,
    string? Email,
    string? Role);

public sealed class ForgeAuthOidcException(string code, string message, int statusCode = 400)
    : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}

public interface IForgeAuthOidcService
{
    bool IsEnabled { get; }
    string? ConfiguredIssuer { get; }
    string ExpectedAppOrigin { get; }

    ForgeAuthAuthorizeStart CreateAuthorizeTransaction();
    Task<VerifiedForgeAuthIdentity> ExchangeCodeAndVerifyAsync(
        string code,
        string state,
        string? txCookie,
        CancellationToken ct);
}
