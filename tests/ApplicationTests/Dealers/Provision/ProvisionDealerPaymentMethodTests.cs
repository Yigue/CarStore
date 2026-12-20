using Application.Abstractions.Authentication;
using Application.Abstractions.Billing;
using Application.Dealers.Provision;
using Domain.Billing;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace ApplicationTests.Dealers.Provision;

/// <summary>saas-v2 F2.4: the sign-up's payment method decides which provider opens the first checkout.</summary>
public class ProvisionDealerPaymentMethodTests
{
    private static Application.UnitTests.TestApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<Application.UnitTests.TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static ProvisionDealerCommand Command(BillingProvider provider) => new(
        DealerName: "Automotors del Sur",
        Subdomain: "automotors",
        AdminEmail: "admin@automotors.com",
        AdminPassword: "Sup3r$ecret!",
        AdminFirstName: "Ana",
        AdminLastName: "García",
        AcceptedTermsVersion: Application.UnitTests.Legal.FakeLegalTermsProvider.CurrentVersion,
        Provider: provider);

    private static Mock<ISubscriptionGateway> Gateway(string checkoutUrl)
    {
        var gateway = new Mock<ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_x");
        gateway.Setup(g => g.CreateCheckoutSessionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CheckoutReturn>(), It.IsAny<BillingInterval>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(checkoutUrl);
        return gateway;
    }

    private static ProvisionDealerCommandHandler Handler(
        Application.UnitTests.TestApplicationDbContext context, ISubscriptionGateway stripe, ISubscriptionGatewayResolver? resolver)
    {
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Returns("hashed");
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var planCatalog = new Mock<IPlanCatalog>();
        planCatalog.Setup(c => c.IsSellable(It.IsAny<string>())).Returns(true);
        return new ProvisionDealerCommandHandler(
            context, context, hasher.Object, publisher.Object, stripe,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance,
            Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), planCatalog.Object,
            gatewayResolver: resolver);
    }

    [Fact]
    public async Task MercadoPago_OpensTheCheckoutThroughMercadoPago_NotStripe()
    {
        using var context = CreateContext();
        var stripe = Gateway("https://checkout.stripe.com/x");
        var mp = Gateway("https://www.mercadopago.com.ar/checkout");
        var resolver = new Mock<ISubscriptionGatewayResolver>();
        resolver.Setup(r => r.IsAvailable(BillingProvider.MercadoPago)).Returns(true);
        resolver.Setup(r => r.For(BillingProvider.MercadoPago)).Returns(mp.Object);

        var result = await Handler(context, stripe.Object, resolver.Object).Handle(Command(BillingProvider.MercadoPago), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.CheckoutUrl.Should().Be("https://www.mercadopago.com.ar/checkout");
        stripe.Verify(g => g.CreateCheckoutSessionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CheckoutReturn>(), It.IsAny<BillingInterval>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UnavailableProvider_IsRefused_BeforeAnyWrite()
    {
        using var context = CreateContext();
        var resolver = new Mock<ISubscriptionGatewayResolver>();
        resolver.Setup(r => r.IsAvailable(BillingProvider.MercadoPago)).Returns(false);

        var result = await Handler(context, Gateway("x").Object, resolver.Object).Handle(Command(BillingProvider.MercadoPago), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Billing.ProviderUnavailable");
        (await context.Users.IgnoreQueryFilters().CountAsync()).Should().Be(0, "nothing is created for a refused payment method");
    }

    [Fact]
    public async Task WithoutResolver_StripeStillOpensTheCheckout()
    {
        using var context = CreateContext();
        var stripe = Gateway("https://checkout.stripe.com/default");

        var result = await Handler(context, stripe.Object, resolver: null).Handle(Command(BillingProvider.Stripe), default);

        result.Value.CheckoutUrl.Should().Be("https://checkout.stripe.com/default");
    }
}
