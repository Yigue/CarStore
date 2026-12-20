using Application.Abstractions.Billing;
using Domain.Billing;
using FluentAssertions;
using Infrastructure.Billing.MercadoPago;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace InfrastructureTests.Billing.MercadoPago;

/// <summary>saas-v2 F2.2/F2.9: the gateway against the simulated provider — no network, no credentials.</summary>
public class MercadoPagoSubscriptionGatewayTests
{
    private readonly SimulatedMercadoPagoClient _mp = new();
    private readonly Guid _dealer = Guid.NewGuid();

    private MercadoPagoSubscriptionGateway Gateway(Action<MercadoPagoOptions>? configure = null)
    {
        var options = new MercadoPagoOptions
        {
            AccessToken = "APP_USR-test",
            WebhookSecret = "secret",
            Plans =
            {
                ["standard"] = new MercadoPagoPlanOptions { MonthlyAmount = 49900m, AnnualAmount = 499000m },
                ["basico"] = new MercadoPagoPlanOptions { MonthlyAmount = 19900m }
            }
        };
        configure?.Invoke(options);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Frontend:BaseUrl"] = "https://app.example.com/" }).Build();
        return new MercadoPagoSubscriptionGateway(_mp, Options.Create(options), config, TimeProvider.System, NullLogger<MercadoPagoSubscriptionGateway>.Instance);
    }

    [Fact]
    public async Task Checkout_CreatesAPendingPreapproval_WithTheDealerPlanAndPrice()
    {
        var url = await Gateway().CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);

        url.Should().StartWith("https://sandbox.mercadopago.local/checkout/");
        var pre = _mp.Preapprovals.Should().ContainSingle().Subject;
        pre.Status.Should().Be("pending");
        pre.Amount.Should().Be(49900m);
        pre.CurrencyId.Should().Be("ARS");
        pre.ExternalReference.Should().Be(MercadoPagoBillingEventTranslator.BuildExternalReference(_dealer, "standard"));
        pre.PayerEmail.Should().Be("d@example.com");
    }

    [Fact]
    public async Task Checkout_Annual_UsesTheAnnualAmountAndCadence()
    {
        await Gateway().CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None, BillingInterval.Annual);

        var pre = _mp.Preapprovals.Single();
        pre.Amount.Should().Be(499000m);
        pre.Frequency.Should().Be(12);
    }

    [Fact]
    public async Task Checkout_DoubleClick_DoesNotCreateASecondPreapproval()
    {
        var gateway = Gateway();
        var first = await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);
        var second = await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);

        second.Should().Be(first);
        _mp.Preapprovals.Should().HaveCount(1);
    }

    [Fact]
    public async Task Checkout_ForAPlanMercadoPagoDoesNotSell_Throws()
    {
        var act = () => Gateway().CreateCheckoutSessionAsync(_dealer, "d@example.com", "enterprise", CheckoutReturn.None);
        await act.Should().ThrowAsync<InvalidOperationException>();

        var annualOnlyMonthlyPlan = () => Gateway().CreateCheckoutSessionAsync(_dealer, "d@example.com", "basico", CheckoutReturn.None, BillingInterval.Annual);
        await annualOnlyMonthlyPlan.Should().ThrowAsync<InvalidOperationException>();
        _mp.Preapprovals.Should().BeEmpty();
    }

    [Fact]
    public void SupportsPlan_ReflectsThePriceTable()
    {
        var gateway = Gateway();
        gateway.SupportsPlan("standard", BillingInterval.Annual).Should().BeTrue();
        gateway.SupportsPlan("basico", BillingInterval.Monthly).Should().BeTrue();
        gateway.SupportsPlan("basico", BillingInterval.Annual).Should().BeFalse();
        gateway.SupportsPlan("nope", BillingInterval.Monthly).Should().BeFalse();
    }

    [Fact]
    public async Task ChangePlan_UpdatesTheRecurringAmount_AndIsIdempotent()
    {
        var gateway = Gateway();
        await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);
        var id = _mp.Preapprovals.Single().Id;
        _mp.Authorize(id);
        var writesBefore = _mp.WriteCalls;

        await gateway.ChangePlanAsync(id, "basico", "basico");
        await gateway.ChangePlanAsync(id, "basico", "basico");

        _mp.Preapprovals.Single().Amount.Should().Be(19900m);
        (_mp.WriteCalls - writesBefore).Should().Be(1);
    }

    [Fact]
    public async Task Cancel_CancelsAtTheProvider_AndRepeatingItIsHarmless()
    {
        var gateway = Gateway();
        await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);
        var id = _mp.Preapprovals.Single().Id;
        _mp.Authorize(id);

        await gateway.CancelSubscriptionAsync(id);
        await gateway.CancelNowAsync(id);
        await gateway.CancelNowAsync("already-gone");

        _mp.Preapprovals.Single().Status.Should().Be("cancelled");
        (await gateway.GetStatusAsync(id)).Should().Be(SubscriptionStatus.Cancelled);
    }

    [Fact]
    public async Task Resume_ReactivatesAPausedSubscription()
    {
        var gateway = Gateway();
        await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None);
        var id = _mp.Preapprovals.Single().Id;
        _mp.Authorize(id);
        _mp.SetStatus(id, "paused");

        await gateway.ResumeSubscriptionAsync(id);

        (await gateway.GetStatusAsync(id)).Should().Be(SubscriptionStatus.Active);
    }

    [Fact]
    public async Task FindSubscriptionForDealer_HealsAPendingRow_WhenMercadoPagoHasIt()
    {
        var gateway = Gateway();
        (await gateway.FindSubscriptionForDealerAsync(_dealer)).Should().BeNull();

        await gateway.CreateCheckoutSessionAsync(_dealer, "d@example.com", "standard", CheckoutReturn.None, BillingInterval.Annual);
        var id = _mp.Preapprovals.Single().Id;
        _mp.Authorize(id, "42");

        var found = await gateway.FindSubscriptionForDealerAsync(_dealer);

        found.Should().NotBeNull();
        found!.SubscriptionId.Should().Be(id);
        found.CustomerId.Should().Be("42");
        found.Status.Should().Be(SubscriptionStatus.Active);
    }

    [Fact]
    public async Task Portal_PointsToTheMercadoPagoAccountPage()
    {
        (await Gateway().CreatePortalSessionAsync("42")).Should().Be(MercadoPagoSubscriptionGateway.ManagementUrl);
    }
}
