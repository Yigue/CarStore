using Domain.Billing;
using MediatR;
using System;

namespace Application.Abstractions.Billing;

/// <summary>
/// Provider-agnostic billing event (sfc ADR C14). A provider translator turns the raw webhook payload
/// into one of these; <c>ApplyBillingEventCommand</c> owns the domain logic. Every event carries the
/// provider event id and the provider timestamp used for out-of-order detection (RN-023).
/// </summary>
public abstract record BillingEvent(string ProviderEventId, DateTime OccurredAtUtc) : INotification
{
    /// <summary>
    /// State events mutate the subscription aggregate and are subject to out-of-order discarding.
    /// Refunds and trial notices are informational and are always applied.
    /// </summary>
    public virtual bool IsStateEvent => true;
}

/// <summary>Subscription created/updated/deleted. A deletion is normalized to <c>ProviderStatus = "canceled"</c>.</summary>
public sealed record SubscriptionChanged(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string CustomerId,
    string SubscriptionId,
    string ProviderStatus,
    DateTime? PeriodStart,
    DateTime? PeriodEnd,
    DateTime? TrialEnd,
    string PriceId,
    Guid? DealerId,
    /// <summary>spr PR 1.1 (ADR B1): <c>metadata.planCode</c>, or the provider's default when absent (legacy event).</summary>
    string PlanCode = DealerSubscription.DefaultPlanCode,
    /// <summary>saas-v2 F2.3: the provider that emitted the event; decides the provider of a row created from it.</summary>
    BillingProvider Provider = BillingProvider.Stripe) : BillingEvent(ProviderEventId, OccurredAtUtc);

public sealed record PaymentSucceeded(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string CustomerId,
    string SubscriptionId,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    /// <summary>saas-v2 F2.5: what was charged, in minor units (0 when the provider did not report it).</summary>
    long AmountMinor = 0,
    string Currency = "",
    /// <summary>saas-v2 F2.5: provider reference of this payment (Stripe invoice id / MP payment id); fiscal key.</summary>
    string? PaymentReference = null) : BillingEvent(ProviderEventId, OccurredAtUtc);

public sealed record PaymentFailed(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string CustomerId,
    string? SubscriptionId,
    int Attempt) : BillingEvent(ProviderEventId, OccurredAtUtc);

public sealed record TrialWillEnd(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string CustomerId,
    string? SubscriptionId,
    DateTime? TrialEndsAtUtc) : BillingEvent(ProviderEventId, OccurredAtUtc)
{
    public override bool IsStateEvent => false;
}

/// <summary>Amounts are in the currency's minor unit (cents), as the provider reports them.</summary>
public sealed record ChargeRefunded(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string CustomerId,
    string ChargeId,
    string? InvoiceId,
    long Amount,
    long AmountRefunded,
    string Currency,
    string? Reason) : BillingEvent(ProviderEventId, OccurredAtUtc)
{
    public bool IsFullRefund => AmountRefunded >= Amount;

    public override bool IsStateEvent => false;
}

public sealed record CheckoutCompleted(
    string ProviderEventId,
    DateTime OccurredAtUtc,
    string? CustomerId,
    string? SubscriptionId,
    Guid? DealerId) : BillingEvent(ProviderEventId, OccurredAtUtc)
{
    // The subscription itself arrives through SubscriptionChanged; the checkout is only an acknowledgement.
    public override bool IsStateEvent => false;
}
