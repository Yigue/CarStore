using Application.Abstractions.Billing;
using Application.Abstractions.Tenancy;
using Application.Billing.Commands.ChangeSubscriptionPlan;
using Application.Billing.Entitlements;
using Application.UnitTests;
using Domain.Billing;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace ApplicationTests.Billing.PlanChange;

/// <summary>saas-v2 F1: self-service plan change (upgrade, downgrade, monthly ↔ annual).</summary>
public class ChangeSubscriptionPlanCommandHandlerTests
{
    private readonly Guid _dealerId = Guid.NewGuid();
    private readonly Mock<ISubscriptionGateway> _gateway = new();
    private readonly Mock<IEntitlementService> _entitlements = new();
    private readonly Mock<IPlanCatalog> _catalog = new();

    public ChangeSubscriptionPlanCommandHandlerTests()
    {
        _catalog.Setup(c => c.IsSellable(It.IsIn("basico", "profesional"))).Returns(true);
        _catalog.Setup(c => c.GetPriceId("basico", BillingInterval.Monthly)).Returns("price_basico_m");
        _catalog.Setup(c => c.GetPriceId("profesional", BillingInterval.Monthly)).Returns("price_pro_m");
        _catalog.Setup(c => c.GetPriceId("profesional", BillingInterval.Annual)).Returns("price_pro_y");
        _catalog.Setup(c => c.GetEntitlementsAsync("basico", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanLimits(MaxVehicles: 30, MaxUsers: 1, MaxApiKeys: null, MaxWebhooks: 0));
        _catalog.Setup(c => c.GetEntitlementsAsync("profesional", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanLimits(MaxVehicles: 150, MaxUsers: 5, MaxApiKeys: null, MaxWebhooks: 5));
        GivenUsage(vehicles: 10, users: 1, webhooks: 0);
    }

    private void GivenUsage(int vehicles, int users, int webhooks) =>
        _entitlements.Setup(e => e.GetUsageReportAsync(_dealerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PlanUsageLine>
            {
                new(PlanResource.Vehicles, vehicles, null, false),
                new(PlanResource.Users, users, null, false),
                new(PlanResource.ApiKeys, 0, null, false),
                new(PlanResource.Webhooks, webhooks, null, false)
            });

    private TestApplicationDbContext ContextWith(DealerSubscription? subscription)
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var context = new TestApplicationDbContext(options, _dealerId);
        if (subscription is not null)
        {
            context.DealerSubscriptions.Add(subscription);
            context.SaveChanges();
        }

        return context;
    }

    private DealerSubscription LiveSubscription(string planCode, string priceId) =>
        DealerSubscription.Create(_dealerId, "cus_1", "sub_1", priceId, DateTime.UtcNow.AddDays(10), planCode);

    private ChangeSubscriptionPlanCommandHandler Handler(TestApplicationDbContext context, bool hasTenant = true) =>
        new(context,
            new InMemorySubscriptionRepository(context),
            Mock.Of<ICurrentTenantService>(t => t.DealerId == _dealerId && t.HasTenant == hasTenant),
            _catalog.Object,
            _entitlements.Object,
            _gateway.Object);

    [Fact]
    public async Task Upgrade_CallsProviderAndUpdatesTheLocalPlan()
    {
        using var context = ContextWith(LiveSubscription("basico", "price_basico_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("Profesional", BillingInterval.Annual), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.PlanCode.Should().Be("profesional");
        _gateway.Verify(g => g.ChangePlanAsync("sub_1", "price_pro_y", "profesional", It.IsAny<CancellationToken>()), Times.Once);
        var row = await context.DealerSubscriptions.SingleAsync();
        row.PlanCode.Should().Be("profesional");
        row.PlanId.Should().Be("price_pro_y");
    }

    [Fact]
    public async Task Downgrade_BelowCurrentUsage_IsRejected_AndProviderIsNotCalled()
    {
        GivenUsage(vehicles: 80, users: 3, webhooks: 2);
        using var context = ContextWith(LiveSubscription("profesional", "price_pro_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("basico", BillingInterval.Monthly), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("PLAN_DOWNGRADE_EXCEEDS_LIMITS");
        _gateway.Verify(g => g.ChangePlanAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        (await context.DealerSubscriptions.SingleAsync()).PlanCode.Should().Be("profesional");
    }

    [Fact]
    public async Task Downgrade_WithinLimits_Succeeds()
    {
        using var context = ContextWith(LiveSubscription("profesional", "price_pro_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("basico", BillingInterval.Monthly), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _gateway.Verify(g => g.ChangePlanAsync("sub_1", "price_basico_m", "basico", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SamePlanAndPrice_IsANoOpSuccess()
    {
        using var context = ContextWith(LiveSubscription("profesional", "price_pro_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("profesional", BillingInterval.Monthly), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _gateway.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnknownPlan_FailsWithUnknownPlanCode()
    {
        using var context = ContextWith(LiveSubscription("basico", "price_basico_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("platino", BillingInterval.Monthly), CancellationToken.None);

        result.Error.Should().Be(DealerSubscriptionErrors.UnknownPlanCode);
    }

    [Fact]
    public async Task IntervalNotSoldForThePlan_FailsWithIntervalUnavailable()
    {
        using var context = ContextWith(LiveSubscription("profesional", "price_pro_m"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("basico", BillingInterval.Annual), CancellationToken.None);

        result.Error.Should().Be(DealerSubscriptionErrors.IntervalUnavailable);
    }

    [Fact]
    public async Task NoProviderSubscriptionYet_FailsWithNoChangeableSubscription()
    {
        using var context = ContextWith(DealerSubscription.CreatePending(_dealerId, "cus_1", string.Empty, "basico"));

        var result = await Handler(context).Handle(
            new ChangeSubscriptionPlanCommand("profesional", BillingInterval.Monthly), CancellationToken.None);

        result.Error.Should().Be(DealerSubscriptionErrors.NoChangeableSubscription);
    }

    [Fact]
    public async Task WithoutTenant_Fails()
    {
        using var context = ContextWith(null);

        var result = await Handler(context, hasTenant: false).Handle(
            new ChangeSubscriptionPlanCommand("profesional", BillingInterval.Monthly), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
    }

    /// <summary>Stands in for the repository the handler now depends on; it reads the same context the test seeded.</summary>
    private sealed class InMemorySubscriptionRepository(TestApplicationDbContext context) : IDealerSubscriptionRepository
    {
        public Task<DealerSubscription?> GetByDealerIdAsync(Guid dealerId, CancellationToken ct = default) =>
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                context.DealerSubscriptions, s => s.DealerId == dealerId, ct);

        public Task<DealerSubscription?> GetByStripeCustomerIdAsync(string stripeCustomerId, CancellationToken ct = default) =>
            Task.FromResult<DealerSubscription?>(null);

        public Task<DealerSubscription?> GetByProviderSubscriptionIdAsync(string subscriptionId, CancellationToken ct = default) =>
            Task.FromResult<DealerSubscription?>(null);

        public Task AddAsync(DealerSubscription subscription, CancellationToken ct = default) =>
            context.DealerSubscriptions.AddAsync(subscription, ct).AsTask();

        public void Update(DealerSubscription subscription) => context.DealerSubscriptions.Update(subscription);
    }
}
