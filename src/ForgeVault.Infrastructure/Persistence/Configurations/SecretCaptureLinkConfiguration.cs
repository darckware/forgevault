using ForgeVault.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ForgeVault.Infrastructure.Persistence.Configurations;

public sealed class SecretCaptureLinkConfiguration : IEntityTypeConfiguration<SecretCaptureLink>
{
    public void Configure(EntityTypeBuilder<SecretCaptureLink> builder)
    {
        builder.ToTable("secret_capture_links");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TokenHash).IsRequired().HasMaxLength(128);
        builder.HasIndex(x => x.TokenHash).IsUnique();

        builder.Property(x => x.SecretName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.SecretType).HasConversion<string>().HasMaxLength(64);
        builder.Property(x => x.Provider).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.CreatedByActorType).IsRequired().HasMaxLength(32);

        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.ExpiresAt).IsRequired();

        builder.HasIndex(x => x.EnvironmentId);
        builder.HasIndex(x => x.CreatedByIdentityId);
        builder.HasIndex(x => x.ExpiresAt);

        builder.HasOne(x => x.Environment)
            .WithMany()
            .HasForeignKey(x => x.EnvironmentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
