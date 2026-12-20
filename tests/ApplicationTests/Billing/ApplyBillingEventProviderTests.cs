using Application.Abstractions.Billing;
using Application.Billing.ApplyBillingEvent;
using Domain.Billing;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ApplicationTests.Billing;

/// <summary>saas-v2 F2.3: the provider of a row comes from the event that created it, and never flips afterwards.</summary>
public class ApplyBillingEventProviderTests
{
    private static SubscriptionChanged Changed(Guid dealer, BillingProvider provider, string status = "active") => new(
        "evt-1", DateTime.UtcNow, "cust-1", "sub-1", status, DateTime.UtcNow, DateTime.UtcNow.AddMonths(1), null, "standard", dealer,
        "standard", provider);

    [Theory]
    [InlineData(BillingProvider.Stripe)]
    [InlineData(BillingProvider.MercadoPago)]
    public async Task NewRow_IsOwnedByTheEventsProvider(BillingProvider provider)
    {
        var dealer = Guid.NewGuid();
        DealerSubscription? added = null;
        var repo = new Mock<IDealerSubscriptionRepository>();
        repo.Setup(r => r.AddAsync(It.IsAny<DealerSubscription>(), It.IsAny<CancellationToken>()))
            .Callback<DealerSubscription, CancellationToken>((s, _) => added = s).Returns(Task.CompletedTask);
        var handler = new ApplyBillingEventCommandHandler(repo.Object, Mock.Of<IPublisher>(), NullLogger<ApplyBillingEventCommandHandler>.Instance);

        var result = await handler.Handle(new ApplyBillingEventCommand(Changed(dealer, provider)), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        added!.Provider.Should().Be(provider);
        added.Status.Should().Be(SubscriptionStatus.Active);
    }

    [Fact]
    public async Task ExistingRow_KeepsItsProvider_WhateverALaterEventSays()
    {
        var dealer = Guid.NewGuid();
        var existing = DealerSubscription.Create(dealer, "cust-1", "sub-1", "standard", provider: BillingProvider.MercadoPago);
        var repo = new Mock<IDealerSubscriptionRepository>();
        repo.Setup(r => r.GetByStripeCustomerIdAsync("cust-1", It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        var handler = new ApplyBillingEventCommandHandler(repo.Object, Mock.Of<IPublisher>(), NullLogger<ApplyBillingEventCommandHandler>.Instance);

        await handler.Handle(new ApplyBillingEventCommand(Changed(dealer, BillingProvider.Stripe)), CancellationToken.None);

        existing.Provider.Should().Be(BillingProvider.MercadoPago);
    }

    [Fact]
    public void LegacyRows_DefaultToStripe()
    {
        DealerSubscription.Create(Guid.NewGuid(), "c", "s", "p").Provider.Should().Be(BillingProvider.Stripe);
        DealerSubscription.CreatePending(Guid.NewGuid(), null, "p").Provider.Should().Be(BillingProvider.Stripe);
    }
}

/// <summary>saas-v2 F2.3: the provisioning row is Stripe-flavoured; a Mercado Pago payer must take it over.</summary>
public class PendingRowProviderAdoptionTests
{
    [Fact]
    public async Task MercadoPagoEvent_TakesOverTheStripePendingRow_AndLaterPaymentsFindIt()
    {
        var dealer = Guid.NewGuid();
        var pending = DealerSubscription.CreatePending(dealer, "cus_placeholder", string.Empty);
        var repo = new Mock<IDealerSubscriptionRepository>();
        repo.Setup(r => r.GetByDealerIdAsync(dealer, It.IsAny<CancellationToken>())).ReturnsAsync(pending);
        var handler = new ApplyBillingEventCommandHandler(repo.Object, Mock.Of<IPublisher>(), NullLogger<ApplyBillingEventCommandHandler>.Instance);

        await handler.Handle(new ApplyBillingEventCommand(new SubscriptionChanged(
            "mp:1", DateTime.UtcNow, "777", "preapp-1", "active", DateTime.UtcNow, DateTime.UtcNow.AddMonths(1), null, "standard", dealer,
            "standard", BillingProvider.MercadoPago)), CancellationToken.None);

        pending.Provider.Should().Be(BillingProvider.MercadoPago);
        pending.StripeCustomerId.Should().Be("777", "renewals are looked up by the provider's payer id");
        pending.StripeSubscriptionId.Should().Be("preapp-1");
        pending.Status.Should().Be(SubscriptionStatus.Active);
    }

    [Fact]
    public void ConfirmedRow_NeverSwitchesProvider()
    {
        var sub = DealerSubscription.Create(Guid.NewGuid(), "cus_1", "sub_1", "price_1");

        sub.AdoptProvider(BillingProvider.MercadoPago, "777").Should().BeFalse();

        sub.Provider.Should().Be(BillingProvider.Stripe);
        sub.StripeCustomerId.Should().Be("cus_1");
    }
}
