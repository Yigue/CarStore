using System.Threading.Tasks;
using Application.Abstractions.Authentication;
using Application.Common;
using Application.Dealers.Provision;
using Domain.DealerSettings;
using Domain.DealerSettings.Events;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;

namespace ApplicationTests.Dealers.Provision;

public class ProvisionDealerCommandHandlerTests
{
    private static Application.UnitTests.TestApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<Application.UnitTests.TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new Application.UnitTests.TestApplicationDbContext(options);
    }

    private static Mock<IPasswordHasher> HasherReturning(string hash = "hashed-pw")
    {
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Returns(hash);
        return hasher;
    }

    // spr PR 1.1 (ADR B1): "standard" is always sellable in these tests — the catalog's provider-facing
    // lookup is irrelevant to the behavior under test here.
    private static Mock<Application.Abstractions.Billing.IPlanCatalog> PlanCatalogStub()
    {
        var catalog = new Mock<Application.Abstractions.Billing.IPlanCatalog>();
        catalog.Setup(c => c.IsSellable(It.IsAny<string>())).Returns(true);
        return catalog;
    }

    private static ProvisionDealerCommand ValidCommand(string subdomain = "automotors") => new(
        DealerName: "Automotors del Sur",
        Subdomain: subdomain,
        AdminEmail: "admin@automotors.com",
        AdminPassword: "Sup3r$ecret!",
        AdminFirstName: "Ana",
        AdminLastName: "García",
        AcceptedTermsVersion: Application.UnitTests.Legal.FakeLegalTermsProvider.CurrentVersion);

    [Fact]
    public async Task Handle_ShouldCreateDealerSettingsAndAdminUser_OnSuccess()
    {
        using var context = CreateContext();
        var hasher = HasherReturning();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);
        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        gateway.Setup(g => g.CreateCheckoutSessionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Application.Abstractions.Billing.CheckoutReturn>(), It.IsAny<Application.Abstractions.Billing.BillingInterval>(), It.IsAny<CancellationToken>())).ReturnsAsync("https://checkout.stripe.com/123");

        var handler = new ProvisionDealerCommandHandler(context, context, hasher.Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);
        var command = ValidCommand();

        var result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.DealerId.Should().NotBe(Guid.Empty);
        result.Value.AdminUserId.Should().NotBe(Guid.Empty);
        result.Value.Subdomain.Should().Be("automotors");
        result.Value.CheckoutUrl.Should().Be("https://checkout.stripe.com/123");

        var settings = await context.DealerSettings
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.DealerId == result.Value.DealerId);
        settings.Should().NotBeNull();
        settings!.HostName.Should().Be("automotors");
        settings.DealerName.Should().Be("Automotors del Sur");

        var user = await context.Users
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == result.Value.AdminUserId);
        user.Should().NotBeNull();
        user!.RoleId.Should().NotBeEmpty();
        user.DealerId.Should().Be(result.Value.DealerId);
        user.Email.Value.Should().Be("admin@automotors.com");
    }

    // spr PR 3.1 (ADR B8), task 3.1.1: the dealer never exists without a subscription row, created
    // Incomplete in the SAME transaction regardless of whether Stripe confirmed a customer. This
    // covers the "Stripe succeeded" half; Handle_ShouldSucceedWithNullCheckoutUrl_WhenStripeGatewayThrows
    // below (already pre-existing) covers the "Stripe failed" half with the same assertion added.
    [Fact]
    public async Task Handle_ShouldCreateIncompleteSubscriptionRow_InSameTransaction_WhenStripeSucceeds()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);
        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        gateway.Setup(g => g.CreateCheckoutSessionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Application.Abstractions.Billing.CheckoutReturn>(), It.IsAny<Application.Abstractions.Billing.BillingInterval>(), It.IsAny<CancellationToken>())).ReturnsAsync("https://checkout.stripe.com/123");

        var handler = new ProvisionDealerCommandHandler(context, context, HasherReturning().Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var result = await handler.Handle(ValidCommand("stripe-ok"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var subscription = await context.DealerSubscriptions
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.DealerId == result.Value.DealerId);
        subscription.Should().NotBeNull("spr ADR B8: provisioning must always create the subscription row");
        subscription!.Status.Should().Be(Domain.Billing.SubscriptionStatus.Incomplete,
            "the row starts Incomplete until Stripe confirms a trial/payment, even when the Stripe customer call itself succeeded");
        subscription.StripeCustomerId.Should().Be("cus_123");
    }

    [Fact]
    public async Task Handle_ShouldUseSameGuid_ForDealerSettingsIdAndDealerId()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);
        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        var handler = new ProvisionDealerCommandHandler(context, context, HasherReturning().Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var result = await handler.Handle(ValidCommand(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var settings = await context.DealerSettings
            .IgnoreQueryFilters()
            .FirstAsync(s => s.DealerId == result.Value.DealerId);
        settings.Id.Should().Be(result.Value.DealerId,
            "Per design ADR-1 the row PK (Id) and the tenant FK (DealerId) must share the same Guid in the provision path.");
    }

    [Fact]
    public async Task Handle_ShouldRollBack_WhenUserWriteFails()
    {
        // The hasher throws inside the User ctor. The transaction's `using` block MUST
        // roll back, leaving zero DealerSettings rows committed.
        using var context = CreateContext();

        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Throws(new InvalidOperationException("hash failed"));

        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        var handler = new ProvisionDealerCommandHandler(context, context, hasher.Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var act = async () => await handler.Handle(ValidCommand(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();

        var settingsCount = await context.DealerSettings.IgnoreQueryFilters().CountAsync();
        settingsCount.Should().Be(0,
            "if the User write fails the transaction MUST roll back and leave zero DealerSettings rows");
    }

    [Fact]
    public async Task Handle_ShouldPublishDealerProvisionedDomainEvent_ExactlyOnce_OnSuccess()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);
        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        var handler = new ProvisionDealerCommandHandler(context, context, HasherReturning().Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var result = await handler.Handle(ValidCommand("acme"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        publisher.Verify(
            p => p.Publish(It.Is<DealerProvisionedDomainEvent>(e =>
                e.DealerId == result.Value.DealerId &&
                e.AdminUserId == result.Value.AdminUserId &&
                e.AdminEmail == "admin@automotors.com" &&
                e.Subdomain == "acme" &&
                e.DashboardUrl.Contains("acme.carstore.com")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_ShouldNotPublishEvent_WhenTransactionFails()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.Hash(It.IsAny<string>())).Throws(new InvalidOperationException("boom"));

        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        var handler = new ProvisionDealerCommandHandler(context, context, hasher.Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(ValidCommand(), CancellationToken.None));

        publisher.Verify(
            p => p.Publish(It.IsAny<DealerProvisionedDomainEvent>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "no event must be published when the transaction rolls back");
    }

    [Fact]
    public async Task Handle_ShouldLowercaseSubdomain_BeforePersist()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);
        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync("cus_123");
        var handler = new ProvisionDealerCommandHandler(context, context, HasherReturning().Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var result = await handler.Handle(ValidCommand("AuToMoToRs"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Subdomain.Should().Be("automotors");
        var settings = await context.DealerSettings
            .IgnoreQueryFilters()
            .FirstAsync(s => s.DealerId == result.Value.DealerId);
        settings.HostName.Should().Be("automotors");
    }

    [Fact]
    public async Task Handle_ShouldSucceedWithNullCheckoutUrl_WhenStripeGatewayThrows()
    {
        using var context = CreateContext();
        var publisher = new Mock<MediatR.IPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<MediatR.INotification>(), It.IsAny<CancellationToken>()))
                 .Returns(Task.CompletedTask);

        var gateway = new Mock<Application.Abstractions.Billing.ISubscriptionGateway>();
        gateway.Setup(g => g.CreateCustomerAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ThrowsAsync(new System.Net.Http.HttpRequestException("Stripe is unreachable"));
        gateway.Setup(g => g.CreateCheckoutSessionAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Application.Abstractions.Billing.CheckoutReturn>(), It.IsAny<Application.Abstractions.Billing.BillingInterval>(), It.IsAny<CancellationToken>()))
               .ThrowsAsync(new System.Net.Http.HttpRequestException("Stripe is unreachable"));

        var handler = new ProvisionDealerCommandHandler(context, context, HasherReturning().Object, publisher.Object, gateway.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProvisionDealerCommandHandler>.Instance, Application.UnitTests.Legal.FakeLegalTermsProvider.Recorder(context), PlanCatalogStub().Object);

        var result = await handler.Handle(ValidCommand("resilient"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.CheckoutUrl.Should().BeNull();

        var settingsCount = await context.DealerSettings.IgnoreQueryFilters().CountAsync(s => s.HostName == "resilient");
        settingsCount.Should().Be(1);

        var userCount = await context.Users.IgnoreQueryFilters().CountAsync(u => u.Email.Value == "admin@automotors.com");
        userCount.Should().Be(1);

        var roles = await context.Roles.IgnoreQueryFilters().Where(r => r.DealerId == result.Value.DealerId).ToListAsync();
        roles.Should().HaveCount(2);
        roles.Select(r => r.Name).Should().Contain(new[] { "Admin", "Cliente" });

        // spr PR 3.1 (ADR B8), task 3.1.1: the "Stripe failed" half of the same guarantee —
        // the subscription row is still created Incomplete, in the same transaction, with a null
        // StripeCustomerId (Stripe was unreachable during provisioning).
        var subscription = await context.DealerSubscriptions
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.DealerId == result.Value.DealerId);
        subscription.Should().NotBeNull("spr ADR B8: a dealer never exists without a subscription row, Stripe outage or not");
        subscription!.Status.Should().Be(Domain.Billing.SubscriptionStatus.Incomplete);
        subscription.StripeCustomerId.Should().BeNull("Stripe never returned a customer id in this scenario");
    }
}