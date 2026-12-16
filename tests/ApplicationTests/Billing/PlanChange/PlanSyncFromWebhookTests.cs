using Application.Abstractions.Billing;
using Application.Billing.ApplyBillingEvent;
using Domain.Billing;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ApplicationTests.Billing.PlanChange;

/// <summary>saas-v2 F1: the Stripe price on a subscription event decides the local plan code.</summary>
public class PlanSyncFromWebhookTests
{
    private static (ApplyBillingEventCommandHandler Handler, DealerSubscription Row) Arrange(string? mappedPlan)
    {
        var dealerId = Guid.NewGuid();
        var row = DealerSubscription.Create(dealerId, "cus_1", "sub_1", "price_basico_m", DateTime.UtcNow.AddDays(10), "basico");

        var repository = new Mock<IDealerSubscriptionRepository>();
        repository.Setup(r => r.GetByStripeCustomerIdAsync("cus_1", It.IsAny<CancellationToken>())).ReturnsAsync(row);

        var catalog = new Mock<IPlanCatalog>();
        catalog.Setup(c => c.FindPlanCodeByPriceId(It.IsAny<string?>())).Returns(mappedPlan);

        var handler = new ApplyBillingEventCommandHandler(
            repository.Object,
            Mock.Of<IPublisher>(),
            NullLogger<ApplyBillingEventCommandHandler>.Instance,
            catalog.Object);
        return (handler, row);
    }

    private static SubscriptionChanged Changed(string priceId) => new(
        "evt_1", DateTime.UtcNow, "cus_1", "sub_1", "active",
        DateTime.UtcNow, DateTime.UtcNow.AddMonths(1), null, priceId, null);

    [Fact]
    public async Task PriceOfAnotherPlan_MovesThePlanCode()
    {
        var (handler, row) = Arrange("profesional");

        await handler.Handle(new ApplyBillingEventCommand(Changed("price_pro_y")), CancellationToken.None);

        row.PlanCode.Should().Be("profesional");
        row.PlanId.Should().Be("price_pro_y");
    }

    [Fact]
    public async Task UnknownPrice_KeepsThePlanCode()
    {
        var (handler, row) = Arrange(null);

        await handler.Handle(new ApplyBillingEventCommand(Changed("price_legacy")), CancellationToken.None);

        row.PlanCode.Should().Be("basico");
        row.PlanId.Should().Be("price_legacy");
    }
}
