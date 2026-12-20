using SharedKernel;
using System;
using Domain.Billing.Events;

namespace Domain.Billing;

public sealed class DealerSubscription : Entity
{
    /// <summary>
    /// spr ADR B1 (D1): "plan único" today — the only sellable plan code. Lives beside <see cref="PlanId"/>
    /// (the Stripe price id) so multi-plan support can be added later without another migration.
    /// </summary>
    public const string DefaultPlanCode = "standard";

    private DealerSubscription()
    {
    }

    /// <summary>saas-v2 F2.3: which provider owns this subscription (default <see cref="BillingProvider.Stripe"/>).</summary>
    public BillingProvider Provider { get; private set; } = BillingProvider.Stripe;

    /// <summary>Provider customer id (historical name — also holds the Mercado Pago payer id).</summary>
    public string? StripeCustomerId { get; private set; }
    public string? StripeSubscriptionId { get; private set; }
    public SubscriptionStatus Status { get; private set; }
    public DateTime? TrialEndsAt { get; private set; }
    public DateTime CurrentPeriodStart { get; private set; }
    public DateTime CurrentPeriodEnd { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public string PlanId { get; private set; } = string.Empty;

    /// <summary>spr PR 1.1 (SPR-02/B1): the plan code, independent of the Stripe price id.</summary>
    public string PlanCode { get; private set; } = DefaultPlanCode;

    /// <summary>
    /// RN-023: provider timestamp (Stripe <c>evt.created</c>) of the newest state event applied to this row.
    /// Null until the first provider event is applied.
    /// </summary>
    public DateTime? LastProviderEventAtUtc { get; private set; }

    public static DealerSubscription Create(
        Guid dealerId,
        string? stripeCustomerId,
        string? stripeSubscriptionId,
        string planId,
        DateTime? trialEndsAt = null,
        string planCode = DefaultPlanCode,
        BillingProvider provider = BillingProvider.Stripe)
    {
        var subscription = new DealerSubscription
        {
            Id = Guid.NewGuid(),
            StripeCustomerId = stripeCustomerId,
            StripeSubscriptionId = stripeSubscriptionId,
            Provider = provider,
            PlanId = planId,
            PlanCode = string.IsNullOrWhiteSpace(planCode) ? DefaultPlanCode : planCode,
            Status = SubscriptionStatus.Trialing,
            TrialEndsAt = trialEndsAt ?? DateTime.UtcNow.AddDays(14),
            CurrentPeriodStart = DateTime.UtcNow,
            CurrentPeriodEnd = trialEndsAt ?? DateTime.UtcNow.AddDays(14)
        };
        subscription.SetDealer(dealerId);
        return subscription;
    }

    /// <summary>
    /// spr ADR B8: the row provisioning always creates. Status is <see cref="SubscriptionStatus.Incomplete"/>
    /// until Stripe confirms a trial or a payment; <paramref name="stripeCustomerId"/> is null when
    /// Stripe was unreachable during provisioning.
    /// </summary>
    public static DealerSubscription CreatePending(Guid dealerId, string? stripeCustomerId, string planId, string planCode = DefaultPlanCode,
        BillingProvider provider = BillingProvider.Stripe)
    {
        var now = DateTime.UtcNow;
        var subscription = new DealerSubscription
        {
            Id = Guid.NewGuid(),
            StripeCustomerId = stripeCustomerId,
            Provider = provider,
            PlanId = planId,
            PlanCode = string.IsNullOrWhiteSpace(planCode) ? DefaultPlanCode : planCode,
            Status = SubscriptionStatus.Incomplete,
            CurrentPeriodStart = now,
            CurrentPeriodEnd = now
        };
        subscription.SetDealer(dealerId);
        return subscription;
    }

    /// <summary>
    /// RN-023: registers a provider state event. Returns false (and changes nothing) when the event is
    /// older than the newest one already applied; an event with the same timestamp is accepted.
    /// </summary>
    public bool TryRegisterProviderEvent(DateTime occurredAtUtc)
    {
        if (LastProviderEventAtUtc.HasValue && occurredAtUtc < LastProviderEventAtUtc.Value)
        {
            return false;
        }

        LastProviderEventAtUtc = occurredAtUtc;
        return true;
    }

    /// <summary>
    /// saas-v2 F2.3: provisioning always leaves a Stripe-flavoured pending row; when the dealer actually pays
    /// through another provider, the first confirmed event from it moves the row there (its customer id replaces
    /// the placeholder one). Only an unconfirmed (<see cref="SubscriptionStatus.Incomplete"/>) row may switch:
    /// once a provider has confirmed a subscription it owns the row for good.
    /// </summary>
    public bool AdoptProvider(BillingProvider provider, string customerId)
    {
        if (Provider == provider || Status != SubscriptionStatus.Incomplete)
        {
            return false;
        }

        Provider = provider;
        StripeCustomerId = customerId;
        StripeSubscriptionId = null;
        return true;
    }

    /// <summary>Links the Stripe customer to a pending row. An existing link is never overwritten.</summary>
    public void AttachStripeCustomer(string stripeCustomerId)
    {
        if (string.IsNullOrWhiteSpace(StripeCustomerId))
        {
            StripeCustomerId = stripeCustomerId;
        }
    }

    /// <summary>Records the plan the dealer actually subscribed to (the Stripe price id).</summary>
    public void SetPlan(string planId)
    {
        if (!string.IsNullOrWhiteSpace(planId))
        {
            PlanId = planId;
        }
    }

    /// <summary>
    /// saas-v2 F1: the dealer is now on <paramref name="planCode"/> (self-service change, or the provider
    /// reporting a price that belongs to another plan). Blank values are ignored, never cleared.
    /// </summary>
    public void ChangePlan(string planCode, string? planId = null)
    {
        if (!string.IsNullOrWhiteSpace(planCode))
        {
            PlanCode = planCode;
        }

        SetPlan(planId ?? string.Empty);
    }

    /// <summary>Stripe confirmed a trial subscription: Incomplete → Trialing.</summary>
    public void StartTrial(string stripeSubscriptionId, DateTime? trialEndsAt, DateTime periodStart, DateTime periodEnd)
    {
        if (Status != SubscriptionStatus.Incomplete)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Trialing);
        }

        Status = SubscriptionStatus.Trialing;
        StripeSubscriptionId = stripeSubscriptionId;
        TrialEndsAt = trialEndsAt;
        CurrentPeriodStart = periodStart;
        CurrentPeriodEnd = periodEnd;
        // Reuses the "left a blocked state" event so the status cache is invalidated.
        Raise(new SubscriptionActivatedDomainEvent(Id, DealerId, stripeSubscriptionId));
    }

    public void Activate(string stripeSubscriptionId, DateTime periodStart, DateTime periodEnd)
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Active);
        }

        if (Status == SubscriptionStatus.Active)
        {
            StripeSubscriptionId = stripeSubscriptionId;
            CurrentPeriodStart = periodStart;
            CurrentPeriodEnd = periodEnd;
            return;
        }

        if (Status == SubscriptionStatus.Trialing || Status == SubscriptionStatus.PastDue || Status == SubscriptionStatus.Suspended || Status == SubscriptionStatus.Incomplete)
        {
            Status = SubscriptionStatus.Active;
            StripeSubscriptionId = stripeSubscriptionId;
            CurrentPeriodStart = periodStart;
            CurrentPeriodEnd = periodEnd;
            Raise(new SubscriptionActivatedDomainEvent(Id, DealerId, stripeSubscriptionId));
            return;
        }

        throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Active);
    }

    public void MarkPastDue()
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.PastDue);
        }

        if (Status == SubscriptionStatus.PastDue)
        {
            return;
        }

        // Stripe "incomplete" is the first payment still unconfirmed, not a late renewal.
        if (Status == SubscriptionStatus.Incomplete)
        {
            return;
        }

        if (Status == SubscriptionStatus.Active)
        {
            Status = SubscriptionStatus.PastDue;
            Raise(new SubscriptionPaymentFailedDomainEvent(Id, DealerId));
            return;
        }

        throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.PastDue);
    }

    public void Suspend()
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Suspended);
        }

        if (Status == SubscriptionStatus.Suspended)
        {
            return;
        }

        if (Status == SubscriptionStatus.Active || Status == SubscriptionStatus.PastDue || Status == SubscriptionStatus.Trialing || Status == SubscriptionStatus.Incomplete)
        {
            Status = SubscriptionStatus.Suspended;
            Raise(new SubscriptionSuspendedDomainEvent(Id, DealerId));
            return;
        }

        throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Suspended);
    }

    public void Cancel()
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Cancelled);
        }

        Status = SubscriptionStatus.Cancelled;
        CancelledAt = DateTime.UtcNow;
        Raise(new SubscriptionCancelledDomainEvent(Id, DealerId, CancelledAt.Value));
    }

    public void RenewPeriod(DateTime periodStart, DateTime periodEnd)
    {
        if (Status == SubscriptionStatus.Cancelled)
        {
            throw new InvalidSubscriptionTransitionException(Status, SubscriptionStatus.Cancelled);
        }

        CurrentPeriodStart = periodStart;
        CurrentPeriodEnd = periodEnd;
    }
}
