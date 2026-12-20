using Application.Abstractions.Billing;
using Application.Abstractions.Tenancy;
using Application.Billing.Commands.CreateCheckoutSession;
using Domain.Billing;
using FluentAssertions;
using Moq;
using Xunit;

namespace ApplicationTests.Billing;

/// <summary>
/// spr ADR B4: the checkout must be bound to the caller's dealer. A dealer must never obtain
/// a checkout session for another dealer, even if it sends that dealer's id in the request.
/// </summary>
public class CreateCheckoutSessionCrossDealerTests
{
    [Fact]
    public async Task DealerAskingForAnotherDealer_IsRejected_AndNoSessionIsCreated()
    {
        var callerDealer = Guid.NewGuid();
        var otherDealer = Guid.NewGuid();

        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.DealerId).Returns(callerDealer);
        tenant.SetupGet(t => t.HasTenant).Returns(true);

        var gateway = new Mock<ISubscriptionGateway>();
        var handler = new CreateCheckoutSessionCommandHandler(Resolver(gateway.Object), tenant.Object, Mock.Of<IPlanCatalog>(p => p.DefaultPlanCode == "standard" && p.IsSellable("standard")));

        var result = await handler.Handle(
            new CreateCheckoutSessionCommand(otherDealer, "x@y.com"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        gateway.Verify(g => g.CreateCheckoutSessionAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CheckoutReturn>(), It.IsAny<Application.Abstractions.Billing.BillingInterval>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DealerAskingForItself_CreatesTheSession()
    {
        var dealer = Guid.NewGuid();

        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.DealerId).Returns(dealer);
        tenant.SetupGet(t => t.HasTenant).Returns(true);

        var gateway = new Mock<ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCheckoutSessionAsync(dealer, "x@y.com", It.IsAny<string>(), It.IsAny<CheckoutReturn>(), It.IsAny<Application.Abstractions.Billing.BillingInterval>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://checkout.stripe.com/pay");

        var handler = new CreateCheckoutSessionCommandHandler(Resolver(gateway.Object), tenant.Object, Mock.Of<IPlanCatalog>(p => p.DefaultPlanCode == "standard" && p.IsSellable("standard")));

        var result = await handler.Handle(
            new CreateCheckoutSessionCommand(dealer, "x@y.com"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Url.Should().Be("https://checkout.stripe.com/pay");
    }

    private static ISubscriptionGatewayResolver Resolver(ISubscriptionGateway stripe, ISubscriptionGateway? mercadoPago = null)
    {
        var resolver = new Mock<ISubscriptionGatewayResolver>();
        resolver.Setup(r => r.IsAvailable(BillingProvider.Stripe)).Returns(true);
        resolver.Setup(r => r.For(BillingProvider.Stripe)).Returns(stripe);
        if (mercadoPago is not null)
        {
            resolver.Setup(r => r.IsAvailable(BillingProvider.MercadoPago)).Returns(true);
            resolver.Setup(r => r.For(BillingProvider.MercadoPago)).Returns(mercadoPago);
            resolver.Setup(r => r.SupportsPlan(BillingProvider.MercadoPago, "standard", It.IsAny<BillingInterval>())).Returns(true);
        }

        return resolver.Object;
    }

    [Fact]
    public async Task MercadoPagoCheckout_GoesThroughTheMercadoPagoGateway()
    {
        var dealer = Guid.NewGuid();
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.DealerId).Returns(dealer);
        tenant.SetupGet(t => t.HasTenant).Returns(true);

        var stripe = new Mock<ISubscriptionGateway>();
        var mp = new Mock<ISubscriptionGateway>();
        mp.Setup(g => g.CreateCheckoutSessionAsync(dealer, "x@y.com", "standard", It.IsAny<CheckoutReturn>(), It.IsAny<BillingInterval>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://www.mercadopago.com.ar/subscriptions/checkout?preapproval_id=abc");

        var handler = new CreateCheckoutSessionCommandHandler(Resolver(stripe.Object, mp.Object), tenant.Object,
            Mock.Of<IPlanCatalog>(p => p.DefaultPlanCode == "standard"));

        var result = await handler.Handle(
            new CreateCheckoutSessionCommand(dealer, "x@y.com", Provider: BillingProvider.MercadoPago), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Url.Should().Contain("mercadopago");
        stripe.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnavailableProvider_IsRejectedBeforeAnySession()
    {
        var dealer = Guid.NewGuid();
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.DealerId).Returns(dealer);
        tenant.SetupGet(t => t.HasTenant).Returns(true);

        var stripe = new Mock<ISubscriptionGateway>();
        var handler = new CreateCheckoutSessionCommandHandler(Resolver(stripe.Object), tenant.Object,
            Mock.Of<IPlanCatalog>(p => p.DefaultPlanCode == "standard" && p.IsSellable("standard")));

        var result = await handler.Handle(
            new CreateCheckoutSessionCommand(dealer, "x@y.com", Provider: BillingProvider.MercadoPago), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Billing.ProviderUnavailable");
        stripe.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MercadoPagoPlanNotInItsPriceTable_IsAnUnknownPlan()
    {
        var dealer = Guid.NewGuid();
        var tenant = new Mock<ICurrentTenantService>();
        tenant.SetupGet(t => t.DealerId).Returns(dealer);
        tenant.SetupGet(t => t.HasTenant).Returns(true);

        var mp = new Mock<ISubscriptionGateway>();
        var handler = new CreateCheckoutSessionCommandHandler(Resolver(new Mock<ISubscriptionGateway>().Object, mp.Object), tenant.Object,
            Mock.Of<IPlanCatalog>(p => p.DefaultPlanCode == "standard"));

        var result = await handler.Handle(
            new CreateCheckoutSessionCommand(dealer, "x@y.com", "enterprise", Provider: BillingProvider.MercadoPago), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        mp.VerifyNoOtherCalls();
    }
}
