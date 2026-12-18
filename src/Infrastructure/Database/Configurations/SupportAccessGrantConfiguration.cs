using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Configurations;

/// <summary>saas-v2 F6.2: dealer-granted, time-limited read-only support access (RN-032).</summary>
internal sealed class SupportAccessGrantConfiguration : IEntityTypeConfiguration<SupportAccessGrant>
{
    public void Configure(EntityTypeBuilder<SupportAccessGrant> builder)
    {
        builder.ToTable("support_access_grants");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.DealerId).IsRequired();
        builder.Property(g => g.GrantedByUserId).IsRequired();
        builder.Property(g => g.SupportIdentifier).HasMaxLength(100).IsRequired();
        builder.Property(g => g.Reason).HasMaxLength(500).IsRequired();
        builder.Property(g => g.DurationHours).IsRequired();
        builder.Property(g => g.GrantedAtUtc).IsRequired();
        builder.Property(g => g.ExpiresAtUtc).IsRequired();
        builder.Ignore(g => g.DomainEvents);
        builder.HasIndex(g => new { g.DealerId, g.GrantedAtUtc })
            .HasDatabaseName("ix_support_access_grants_dealer_id_granted_at");
    }
}
