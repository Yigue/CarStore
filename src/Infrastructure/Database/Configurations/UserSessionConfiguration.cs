using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Configurations;

/// <summary>saas-v2 F5.4. Keyed by user, deliberately without a tenant filter (platform admins have no dealer).</summary>
internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.UserId).IsRequired();
        builder.Property(s => s.UserAgent).HasMaxLength(UserSession.UserAgentMaxLength);
        builder.Property(s => s.IpAddress).HasMaxLength(UserSession.IpAddressMaxLength);
        builder.Property(s => s.DeviceFingerprint).HasMaxLength(64).IsRequired();
        builder.HasIndex(s => new { s.UserId, s.ExpiresAtUtc });
        builder.HasIndex(s => new { s.UserId, s.DeviceFingerprint });
    }
}
