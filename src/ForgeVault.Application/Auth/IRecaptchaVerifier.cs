namespace ForgeVault.Application.Auth;

public sealed record RecaptchaResolvedConfig(string SecretKey, string SiteKey);

public interface IRecaptchaConfigProvider
{
    Task<RecaptchaResolvedConfig> ResolveAsync(CancellationToken ct);
}

public interface IRecaptchaVerifier
{
    Task<bool> VerifyAsync(string? token, CancellationToken ct);
}
