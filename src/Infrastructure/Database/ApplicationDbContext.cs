using Application.Abstractions.Data;
using Application.Abstractions.Tenancy;
using Domain.Appointments;
using Domain.Cars;
using Domain.Cars.Attributes;
using Domain.Clients;
using Domain.Financial;
using Domain.Financial.Attributes;
using Domain.Leads;
using Domain.Quotes;
using Domain.Sales;

using Domain.Users;
using DealerSettingsEntity = Domain.DealerSettings.DealerSettings;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using SharedKernel;
using Newtonsoft.Json;
using Domain.Shared;
using Infrastructure.Persistence.Configurations.ValueObjects;
using Domain.Billing;
using Domain.Webhooks;

namespace Infrastructure.Database;

public sealed class ApplicationDbContext : DbContext, IApplicationDbContext, Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.IDataProtectionKeyContext
{
    private readonly IPublisher publisher;
    private readonly ICurrentTenantService _tenantService;

    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options, 
        IPublisher _publisher,
        ICurrentTenantService tenantService) : base(options)
    {
        publisher = _publisher;
        _tenantService = tenantService;
    }

    public DbSet<Car> Cars { get; set; }
    public DbSet<Client> Clients { get; set; }
    public DbSet<Quote> Quotes { get; set; }
    public DbSet<Sale> Sales { get; set; }
    public DbSet<Modelo> Modelo { get; set; }
    public DbSet<Marca> Marca { get; set; }
    public DbSet<FinancialTransaction> Transactions { get; set; }
    public DbSet<TransactionCategory> TransactionCategories { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<UserPermission> UserPermissions { get; set; }
    public DbSet<Role> Roles { get; set; }
    public DbSet<RolePermission> RolePermissions { get; set; }
    public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
    public DbSet<UserActionToken> UserActionTokens { get; set; }
    public DbSet<UserSession> UserSessions { get; set; }
    public DbSet<OutboxMessage> OutboxMessages { get; set; }
    public DbSet<CarImage> CarImages { get; set; }
    public DbSet<ReconditioningTask> ReconditioningTasks { get; set; }
    public DbSet<DealerSettingsEntity> DealerSettings { get; set; }
    public DbSet<Lead> Leads { get; set; }
    public DbSet<LeadActivity> LeadActivities { get; set; }
    public DbSet<Domain.Documents.Document> Documents { get; set; }
    public DbSet<Appointment> Appointments { get; set; }
    public DbSet<BackfillAudit> BackfillAudits { get; set; }
    public DbSet<DealerSubscription> DealerSubscriptions { get; set; }
    public DbSet<Domain.Legal.LegalAcceptance> LegalAcceptances { get; set; }
    public DbSet<Domain.Tenancy.TenantExport> TenantExports { get; set; }
    public DbSet<Domain.Tenancy.TenantPurgeRecord> TenantPurgeRecords { get; set; }
    public DbSet<Domain.Tenancy.PendingStorageDeletion> PendingStorageDeletions { get; set; }
    public DbSet<ProcessedStripeEvent> ProcessedStripeEvents { get; set; }
    public DbSet<BillingReconciliationFlag> BillingReconciliationFlags { get; set; }
    public DbSet<BillingRefundRecord> BillingRefundRecords { get; set; }
    public DbSet<FiscalInvoice> FiscalInvoices { get; set; }
    public DbSet<SubscriptionCancellation> SubscriptionCancellations { get; set; }
    public DbSet<WebhookSubscription> WebhookSubscriptions { get; set; }
    public DbSet<WebhookDelivery> WebhookDeliveries { get; set; }
    public DbSet<Domain.Platform.PlatformAuditLogEntry> PlatformAuditLogs { get; set; }
    public DbSet<Domain.Auditing.DealerAuditLogEntry> DealerAuditLogs { get; set; }
    public DbSet<Domain.Currency.DealerExchangeRate> DealerExchangeRates { get; set; }
    public DbSet<Domain.Deposits.Deposit> Deposits { get; set; }
    public DbSet<Domain.Users.UserPreferences> UserPreferences { get; set; }
    public DbSet<Domain.Cars.VehicleLien> VehicleLiens { get; set; }
    public DbSet<Domain.Suppliers.Supplier> Suppliers { get; set; }
    public DbSet<Domain.Marketing.Subscriber> Subscribers { get; set; }
    public DbSet<Domain.Integrations.DealerIntegration> DealerIntegrations { get; set; }
    public DbSet<Domain.Integrations.IntegrationCommand> IntegrationCommands { get; set; }
    public DbSet<Domain.Integrations.ExternalListing> ExternalListings { get; set; }
    // sfc C1.4 / B13: Meta Leads Ads webhook idempotency on leadgen_id.
    public DbSet<Domain.Leads.ProcessedMetaLeadEvent> ProcessedMetaLeadEvents { get; set; }
    public DbSet<Domain.Commissions.SaleCommission> SaleCommissions { get; set; }
    public DbSet<Domain.Commissions.CommissionPolicy> CommissionPolicies { get; set; }
    public DbSet<Domain.Users.UserDealerMembership> UserDealerMemberships { get; set; }
    // sfc C1.1 / ADR C22: Data Protection key ring (not tenant data).
    public DbSet<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey> DataProtectionKeys { get; set; }
    public DbSet<Domain.AfterSales.WarrantyRecord> WarrantyRecords { get; set; }
    public DbSet<Domain.AfterSales.ServiceReminder> ServiceReminders { get; set; }
    public DbSet<Domain.Branches.Branch> Branches { get; set; }
    public DbSet<Domain.Branches.UserBranch> UserBranches { get; set; }
    public DbSet<Domain.Notifications.Notification> Notifications { get; set; }
    public DbSet<Domain.Notifications.NotificationRead> NotificationReads { get; set; }
    public DbSet<Domain.Users.SupportAccessGrant> SupportAccessGrants { get; set; }
    public DbSet<Domain.Common.DealerSequence> DealerSequences { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        var isSqlite = Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (!isSqlite)
        {
            modelBuilder.HasDefaultSchema(Schemas.Default);

            // qa-p0-blockers C1 (D1 superseded, 2026-08-03): map the Postgres-only
            // public.f_unaccent(text) SQL wrapper (created by the AddClientSearchNameColumn
            // migration) so LINQ predicates can unaccent the search TERM in the database,
            // matching the same dictionary that produced the stored search_name column.
            // Postgres-only: the function does not exist under SQLite's EnsureCreated() path.
            modelBuilder.HasDbFunction(
                    typeof(Application.Clients.ClientSearchFunctions)
                        .GetMethod(nameof(Application.Clients.ClientSearchFunctions.Unaccent))!)
                .HasName("f_unaccent")
                .HasSchema("public");

            // qa-p0-blockers C1: accent/case-insensitive client search is served by a STORED
            // generated column instead of a nondeterministic ICU collation, because
            // nondeterministic collations never support LIKE in PostgreSQL (confirmed live:
            // "0A000: nondeterministic collations are not supported for LIKE").
            //
            // Collation-propagation trap: a generated column derives its collation from its
            // source expression unless pinned. FirstName/LastName carry no explicit collation
            // today, but pinning "C" guarantees a deterministic one regardless, so this column
            // can never silently regress into the same 0A000 error.
            //
            // Postgres-only, hence configured here and not in ClientConfiguration: both the
            // f_unaccent(...) computed SQL and the "C" collation are unknown to SQLite.
            modelBuilder.Entity<Client>()
                .Property<string>("SearchName")
                .HasColumnName("search_name")
                .HasColumnType("text")
                .UseCollation("C")
                .HasComputedColumnSql(
                    "lower(f_unaccent(first_name || ' ' || last_name))",
                    stored: true);

            modelBuilder.Entity<Client>()
                .HasIndex("SearchName")
                .HasDatabaseName("ix_clients_search_name_trgm")
                .HasMethod("gin")
                .HasOperators("gin_trgm_ops");

            // REQ-VMS-7: partial UNIQUE index "one cover per car" (Postgres only — the filter
            // SQL is not portable to SQLite's EnsureCreated()).
            modelBuilder.Entity<CarImage>()
                .HasIndex(ci => ci.CarId)
                .IsUnique()
                .HasFilter("is_cover = true")
                .HasDatabaseName("ux_car_images_car_id_is_cover");

            // Map RowVersion to the Postgres xmin system column (concurrency token).
            // xmin is a Postgres system column — no CREATE COLUMN in migrations.
            // The manual migration 20260628_AddDealerSuspensionColumns does NOT include xmin;
            // this mapping is Postgres-runtime-only.
            modelBuilder.Entity<DealerSettingsEntity>()
                .Property(s => s.RowVersion)
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .IsConcurrencyToken()
                .ValueGeneratedOnAddOrUpdate();
        }

        var indexBuilder = modelBuilder.Entity<DealerSettingsEntity>()
            .HasIndex(s => new { s.HostName, s.IsActive })
            .HasDatabaseName("ix_dealer_settings_host_name_active_lookup")
            .IsUnique(false);
            
        if (!isSqlite)
        {
            indexBuilder.HasFilter("is_active = true");
        }

        // Ignorar DealerId en entidades compartidas (catálogo)
        modelBuilder.Entity<Marca>().Ignore(x => x.DealerId);
        modelBuilder.Entity<Modelo>().Ignore(x => x.DealerId);
        modelBuilder.Entity<CarImage>().Ignore(x => x.DealerId);

        modelBuilder.Entity<TransactionCategory>()
            .HasIndex(x => x.DealerId)
            .HasDatabaseName("ix_transaction_categories_dealer_id");

        // User configuration (Email + Role + length constraints) vive en
        // Infrastructure/Database/Configurations/UserConfiguration.cs y se
        // aplica via ApplyConfigurationsFromAssembly() arriba.

        // Multi-tenancy: Global Query Filters
        // Automatically filter all queries by DealerId
        // This ensures data isolation between tenants (concesionarias)
        // 
        // NOTE: We use the _tenantService field in the expression so EF Core 
        // evaluates DealerId at query time, not at model building time.
        // When HasTenant is false (migrations/background jobs), filters are not applied.
        
        // Withdrawn vehicles stay in the table because Quote/Sale/Lead/Appointment/Transaction
        // rows still reference them (DeleteCarCommandHandler), but they must vanish from the
        // catalogue, the dashboard and every report — same contract as Client and Quote.
        // saas-v2 F2.5: a dealer only ever sees its own fiscal documents; the issuing job (no tenant) sees all.
        modelBuilder.Entity<FiscalInvoice>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Car>().HasQueryFilter(x =>
            (!_tenantService.HasTenant || x.DealerId == _tenantService.DealerId) && !x.IsDeleted);
        modelBuilder.Entity<Client>().HasQueryFilter(x =>
            (!_tenantService.HasTenant || x.DealerId == _tenantService.DealerId) && !x.IsDeleted);
        modelBuilder.Entity<Quote>().HasQueryFilter(x =>
            (!_tenantService.HasTenant || x.DealerId == _tenantService.DealerId) && !x.IsDeleted);
        modelBuilder.Entity<Sale>().HasQueryFilter(x => 
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<FinancialTransaction>().HasQueryFilter(x => 
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<User>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        // Security review (sfc A3.1): this filter was always assumed to exist — every cross-tenant
        // Role query in this codebase (BackfillDefaultRoles, DealerAccessResolver,
        // PermissionCacheInvalidator, RegisterUserCommandHandler) already calls .IgnoreQueryFilters()
        // on it, and CreateRoleCommandHandler's own comment claims it. It was never actually added,
        // which left UpdateRoleCommandHandler and DeleteRoleCommandHandler's unscoped role lookups
        // open to any dealer operating on any OTHER dealer's role by RoleId (cross-tenant IDOR).
        modelBuilder.Entity<Role>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<DealerSettingsEntity>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Lead>().HasQueryFilter(x =>
            (!_tenantService.HasTenant || x.DealerId == _tenantService.DealerId) && x.Status != Domain.Leads.LeadStatus.Archivado);
        modelBuilder.Entity<LeadActivity>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Documents.Document>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<ReconditioningTask>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Appointment>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<BackfillAudit>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<DealerSubscription>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Tenancy.TenantExport>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<WebhookSubscription>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<WebhookDelivery>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Auditing.DealerAuditLogEntry>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Currency.DealerExchangeRate>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Deposits.Deposit>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Cars.VehicleLien>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Suppliers.Supplier>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Marketing.Subscriber>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Integrations.DealerIntegration>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Integrations.IntegrationCommand>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Integrations.ExternalListing>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Commissions.SaleCommission>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Commissions.CommissionPolicy>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Users.UserDealerMembership>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.AfterSales.WarrantyRecord>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.AfterSales.ServiceReminder>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Branches.Branch>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Notifications.Notification>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<Domain.Users.SupportAccessGrant>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        // sfc B4.3: tenant-scoped like DealerSettings/Branch; the real allocation path bypasses
        // this filter entirely via raw SQL (DealerSequenceAllocator), so it only matters for the
        // InMemory fallback and any future admin tooling that queries the DbSet directly.
        modelBuilder.Entity<Domain.Common.DealerSequence>().HasQueryFilter(x =>
            !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        modelBuilder.Entity<TransactionCategory>().HasQueryFilter(x =>
            x.DealerId == Guid.Empty || !_tenantService.HasTenant || x.DealerId == _tenantService.DealerId);
        // Note: Marca, Modelo, CarImage are shared across tenants (catalog data)
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ConfigureWarnings(warnings =>
            warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning)
                    .Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    }

    public async Task<bool> TryConsumeUserActionTokenAsync(Guid tokenId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        int rows = await UserActionTokens
            .Where(t => t.Id == tokenId && t.ConsumedAtUtc == null && t.ExpiresAtUtc > nowUtc)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.ConsumedAtUtc, (DateTime?)nowUtc), cancellationToken);

        return rows == 1;
    }

    public void DetachEntity(object entity)
    {
        Entry(entity).State = EntityState.Detached;
    }

    // Implement interface methods
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // RN-016: legal acceptance records are append-only audit evidence.
        if (ChangeTracker.Entries<Domain.Legal.LegalAcceptance>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("LegalAcceptance records are append-only and cannot be modified or deleted.");
        }

        var outboxMessages = ChangeTracker
            .Entries<Entity>()
            .Select(entry => entry.Entity)
            .SelectMany(entity =>
            {
                var domainEvents = entity.DomainEvents;
                entity.ClearDomainEvents();
                return domainEvents.Select(ev => (entity, ev));
            })
            .Select(pair => new OutboxMessage
            {
                Id = Guid.NewGuid(),
                OccurredOnUtc = DateTime.UtcNow,
                Type = pair.ev.GetType().Name,
                Content = JsonConvert.SerializeObject(
                    pair.ev,
                    new JsonSerializerSettings
                    {
                        TypeNameHandling = TypeNameHandling.None
                    }),
                AggregateId = pair.entity.Id,
                AggregateType = pair.entity.GetType().Name,
                DealerId = pair.entity.DealerId == Guid.Empty ? null : pair.entity.DealerId
            })
            .ToList();

        AddRange(outboxMessages);

        return await base.SaveChangesAsync(cancellationToken);
    }
}
