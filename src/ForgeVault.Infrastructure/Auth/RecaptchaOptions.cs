namespace ForgeVault.Infrastructure.Auth;

public sealed class RecaptchaOptions
{
    // Google reCAPTCHA v2 (login screen). ForgeVault resolves its own RECAPTCHA_SECRET_KEY
    // and RECAPTCHA_SITE_KEY directly from its encrypted vault (project/environment below),
    // falling back to these options only when not yet provisioned in the vault.
    public string SecretKey { get; set; } = string.Empty;
    public string SiteKey { get; set; } = string.Empty;
    public string VaultOrganizationSlug { get; set; } = "darckware";
    public string VaultProjectSlug { get; set; } = "forgevault";
    public string VaultEnvironmentName { get; set; } = "Production";
    public string SecretKeyName { get; set; } = "RECAPTCHA_SECRET_KEY";
    public string SiteKeyName { get; set; } = "RECAPTCHA_SITE_KEY";
}
