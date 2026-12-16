using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Configurations;

/// <summary>saas-v2 F4.3: billing history, kept after the tenant purge (no FKs, no tenant filter).</summary>
internal sealed class SubscriptionCancellationConfiguration : IEntityTypeConfiguration<SubscriptionCancellation>
{
    public void Configure(EntityTypeBuilder<SubscriptionCancellation> builder)
    {
        builder.ToTable("subscription_cancellations");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.DealerId).IsRequired();
        builder.Property(c => c.SubscriptionId).IsRequired();
        builder.Property(c => c.Reason).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(c => c.Outcome).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(c => c.Comment).HasMaxLength(SubscriptionCancellation.CommentMaxLength);
        builder.Property(c => c.PlanCode).HasMaxLength(64).IsRequired();
        builder.Property(c => c.RequestedAtUtc).IsRequired();
        builder.Property(c => c.EffectiveAtUtc).IsRequired();

        builder.Ignore(c => c.DomainEvents);

        builder.HasIndex(c => new { c.DealerId, c.RequestedAtUtc }).HasDatabaseName("ix_subscription_cancellations_dealer_id_requested_at_utc");
        builder.HasIndex(c => c.RequestedAtUtc).HasDatabaseName("ix_subscription_cancellations_requested_at_utc");
    }
}
