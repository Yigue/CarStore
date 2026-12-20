using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.Database.Configurations;

/// <summary>
/// Billing history kept after the tenant purge (no foreign key to the dealer or subscription). The tenant query
/// filter lives in <see cref="ApplicationDbContext"/>.
/// </summary>
internal sealed class FiscalInvoiceConfiguration : IEntityTypeConfiguration<FiscalInvoice>
{
    public void Configure(EntityTypeBuilder<FiscalInvoice> builder)
    {
        builder.ToTable("fiscal_invoices");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.DealerId).IsRequired();
        builder.Property(x => x.SubscriptionId).IsRequired();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.Provider).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.SourceKey).HasMaxLength(300).IsRequired();
        builder.Property(x => x.PaymentReference).HasMaxLength(255).IsRequired();
        builder.Property(x => x.Currency).HasMaxLength(10).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Cae).HasMaxLength(20);
        builder.Property(x => x.Number).HasMaxLength(20);
        builder.Property(x => x.DocumentType).HasMaxLength(4);
        builder.Property(x => x.LastError).HasMaxLength(500);
        builder.Property(x => x.CreatedAtUtc).IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.SourceKey).IsUnique().HasDatabaseName(FiscalInvoice.SourceKeyUniqueIndex);
        builder.HasIndex(x => new { x.DealerId, x.CreatedAtUtc }).HasDatabaseName("ix_fiscal_invoices_dealer_id_created_at_utc");
        builder.HasIndex(x => new { x.Status, x.NextAttemptAtUtc }).HasDatabaseName("ix_fiscal_invoices_status_next_attempt");
        builder.HasIndex(x => x.PaymentReference).HasDatabaseName("ix_fiscal_invoices_payment_reference");
    }
}
