namespace ForgeVault.Domain.Entities;

// One-time, short-lived, scope-bound capture link that allows a browser session (human or
// headless agent browser) to submit a secret value directly into ForgeVault without passing
// the plaintext value through an LLM conversation or MCP tool arguments.
// Only the SHA-256 hash of the raw token is stored; the raw value is never persisted here.
public sealed class SecretCaptureLink
{
    public Guid Id { get; set; }
    public required string TokenHash { get; set; }
    public Guid EnvironmentId { get; set; }
    public required string SecretName { get; set; }
    public SecretType SecretType { get; set; } = SecretType.ApiKey;
    public string? Provider { get; set; }
    public string? Description { get; set; }
    public bool AllowRotate { get; set; }
    public Guid CreatedByIdentityId { get; set; }
    public required string CreatedByActorType { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public Guid? CreatedSecretId { get; set; }

    public Environment? Environment { get; set; }
}
