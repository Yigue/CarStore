using Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Configurations;

/// <summary>saas-v2 F4.2: in-app notifications, idempotent per (dealer, dedupe key).</summary>
internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.DealerId).IsRequired();
        builder.Property(n => n.Kind).HasMaxLength(60).IsRequired();
        builder.Property(n => n.Title).HasMaxLength(Notification.MaxTitleLength).IsRequired();
        builder.Property(n => n.Body).HasMaxLength(Notification.MaxBodyLength);
        builder.Property(n => n.LinkPath).HasMaxLength(200);
        builder.Property(n => n.Audience).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(n => n.DedupeKey).HasMaxLength(Notification.MaxKeyLength).IsRequired();
        builder.Ignore(n => n.DomainEvents);
        builder.HasIndex(n => new { n.DealerId, n.DedupeKey }).IsUnique().HasDatabaseName("ux_notifications_dealer_id_dedupe_key");
        builder.HasIndex(n => new { n.DealerId, n.CreatedAtUtc }).HasDatabaseName("ix_notifications_dealer_id_created_at");
    }
}

internal sealed class NotificationReadConfiguration : IEntityTypeConfiguration<NotificationRead>
{
    public void Configure(EntityTypeBuilder<NotificationRead> builder)
    {
        builder.ToTable("notification_reads");
        builder.HasKey(r => new { r.NotificationId, r.UserId });
        builder.HasIndex(r => r.UserId).HasDatabaseName("ix_notification_reads_user_id");
    }
}
