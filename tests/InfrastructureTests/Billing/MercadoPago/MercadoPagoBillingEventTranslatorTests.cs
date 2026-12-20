using Application.Abstractions.Billing;
using Domain.Billing;
using FluentAssertions;
using Infrastructure.Billing.MercadoPago;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace InfrastructureTests.Billing.MercadoPago;

/// <summary>saas-v2 F2.2/F2.9 (ADR C14): Mercado Pago resources → provider-neutral billing events.</summary>
public class MercadoPagoBillingEventTranslatorTests
{
    private readonly SimulatedMercadoPagoClient _mp = new();
    private readonly Guid _dealer = Guid.NewGuid();

    private MercadoPagoBillingEventTranslator Translator() =>
        new(_mp, Options.Create(new MercadoPagoOptions()), NullLogger<MercadoPagoBillingEventTranslator>.Instance);

    private async Task<MpPreapproval> NewPreapprovalAsync(string plan = "standard", BillingInterval interval = BillingInterval.Monthly)
    {
        return await _mp.CreatePreapprovalAsync(new MpCreatePreapproval(
            "CarStore", MercadoPagoBillingEventTranslator.BuildExternalReference(_dealer, plan, interval), "dealer@example.com",
            49900m, "ARS", interval == BillingInterval.Annual ? 12 : 1, "months", 14, "https://app/dashboard", null),
            Guid.NewGuid().ToString());
    }

    private static MercadoPagoNotification Notify(string type, string id) => new(type, id, "updated", "req");

    [Fact]
    public async Task AuthorizedPreapproval_BecomesAnActiveSubscriptionChange_ForTheRightDealerAndPlan()
    {
        var pre = await NewPreapprovalAsync("profesional");
        _mp.Authorize(pre.Id, "777");

        var evt = await Translator().TranslateAsync(Notify("subscription_preapproval", pre.Id));

        var changed = evt.Should().BeOfType<SubscriptionChanged>().Subject;
        changed.ProviderStatus.Should().Be("active");
        changed.DealerId.Should().Be(_dealer);
        changed.PlanCode.Should().Be("profesional");
        changed.PriceId.Should().Be("profesional");
        changed.CustomerId.Should().Be("777");
        changed.SubscriptionId.Should().Be(pre.Id);
        changed.Provider.Should().Be(BillingProvider.MercadoPago);
        changed.PeriodEnd.Should().NotBeNull();
        changed.PeriodStart.Should().BeBefore(changed.PeriodEnd!.Value);
        changed.ProviderEventId.Length.Should().BeLessThanOrEqualTo(64);
    }

    [Theory]
    [InlineData("pending", "incomplete")]
    [InlineData("paused", "past_due")]
    [InlineData("cancelled", "canceled")]
    public async Task PreapprovalStatuses_MapToTheNormalizedVocabulary(string mpStatus, string expected)
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id);
        _mp.SetStatus(pre.Id, mpStatus);

        var evt = await Translator().TranslateAsync(Notify("subscription_preapproval", pre.Id));

        evt.Should().BeOfType<SubscriptionChanged>().Which.ProviderStatus.Should().Be(expected);
    }

    [Fact]
    public async Task NewerStateOfTheSameResource_GetsANewEventId_ButRedeliveryKeepsIt()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id);
        var first = await Translator().TranslateAsync(Notify("subscription_preapproval", pre.Id));
        var redelivered = await Translator().TranslateAsync(Notify("subscription_preapproval", pre.Id));
        _mp.SetStatus(pre.Id, "paused");
        var newer = await Translator().TranslateAsync(Notify("subscription_preapproval", pre.Id));

        redelivered!.ProviderEventId.Should().Be(first!.ProviderEventId);
        newer!.ProviderEventId.Should().NotBe(first.ProviderEventId);
        newer.OccurredAtUtc.Should().BeAfter(first.OccurredAtUtc);
    }

    [Fact]
    public async Task ApprovedCharge_BecomesPaymentSucceeded_WithAFreshPeriod()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id, "777");
        var charge = _mp.AddCharge(pre.Id, "approved");

        var evt = await Translator().TranslateAsync(Notify("subscription_authorized_payment", charge.Id));

        var paid = evt.Should().BeOfType<PaymentSucceeded>().Subject;
        paid.CustomerId.Should().Be("777");
        paid.SubscriptionId.Should().Be(pre.Id);
        paid.PeriodEnd.Should().BeAfter(paid.PeriodStart);
    }

    [Fact]
    public async Task RejectedCharge_BecomesPaymentFailed_WithTheAttemptNumber()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id, "777");
        var charge = _mp.AddCharge(pre.Id, "rejected", retryAttempt: 2);

        var evt = await Translator().TranslateAsync(Notify("subscription_authorized_payment", charge.Id));

        evt.Should().BeOfType<PaymentFailed>().Which.Attempt.Should().Be(2);
    }

    [Theory]
    [InlineData("scheduled")]
    [InlineData("recycling")]
    public async Task ChargesStillInFlight_ProduceNoEvent(string status)
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id);
        var charge = _mp.AddCharge(pre.Id, "pending", status: status);

        (await Translator().TranslateAsync(Notify("subscription_authorized_payment", charge.Id))).Should().BeNull();
    }

    [Fact]
    public async Task RefundedPayment_BecomesChargeRefunded_InMinorUnits()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id, "777");
        var charge = _mp.AddCharge(pre.Id, "approved");
        await _mp.RefundPaymentAsync(charge.PaymentId!, null, "k1");

        var evt = await Translator().TranslateAsync(Notify("payment", charge.PaymentId!));

        var refund = evt.Should().BeOfType<ChargeRefunded>().Subject;
        refund.IsFullRefund.Should().BeTrue();
        refund.Amount.Should().Be(4_990_000);
        refund.Currency.Should().Be("ars");
        refund.CustomerId.Should().Be("777");
    }

    [Fact]
    public async Task PartialRefund_IsNotAFullRefund()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id);
        var charge = _mp.AddCharge(pre.Id, "approved");
        await _mp.RefundPaymentAsync(charge.PaymentId!, 10000m, "k1");

        var evt = await Translator().TranslateAsync(Notify("payment", charge.PaymentId!));

        evt.Should().BeOfType<ChargeRefunded>().Which.IsFullRefund.Should().BeFalse();
    }

    [Fact]
    public async Task PlainApprovedPayment_ProducesNoEvent()
    {
        var pre = await NewPreapprovalAsync();
        _mp.Authorize(pre.Id);
        var charge = _mp.AddCharge(pre.Id, "approved");

        (await Translator().TranslateAsync(Notify("payment", charge.PaymentId!))).Should().BeNull();
    }

    [Fact]
    public async Task UnknownTopic_IsIgnored()
    {
        (await Translator().TranslateAsync(Notify("merchant_order", "1"))).Should().BeNull();
    }

    [Fact]
    public async Task MissingResource_FailsAsATransientNotFound_SoTheJobRetries()
    {
        var act = () => Translator().TranslateAsync(Notify("subscription_preapproval", "does-not-exist"));

        (await act.Should().ThrowAsync<MercadoPagoApiException>()).Which.StatusCode.Should().Be(404);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid:standard:m")]
    public void ExternalReference_FallsBackSafely(string? reference)
    {
        var (dealer, plan) = MercadoPagoBillingEventTranslator.ParseExternalReference(reference);

        dealer.Should().BeNull();
        plan.Should().Be(DealerSubscription.DefaultPlanCode);
    }

    [Fact]
    public void ExternalReference_RoundTrips()
    {
        var id = Guid.NewGuid();
        var reference = MercadoPagoBillingEventTranslator.BuildExternalReference(id, "premium", BillingInterval.Annual);

        MercadoPagoBillingEventTranslator.ParseExternalReference(reference).Should().Be((id, "premium"));
    }
}
