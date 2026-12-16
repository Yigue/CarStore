using System;
using System.Threading;
using System.Threading.Tasks;
using Application.Abstractions.Billing;
using Domain.Billing;

namespace WebApiTests.Fakes;

public sealed class FakeSubscriptionGateway : ISubscriptionGateway
{
    // spr PR 1.1: ISubscriptionGateway grew planCode/CheckoutReturn (ADR B1). This fake ignores both —
    // it never talks to a real provider — but must match the interface to keep WebApiTests compiling.
    public Task<string> CreateCheckoutSessionAsync(Guid dealerId, string dealerEmail, string planCode, CheckoutReturn checkoutReturn,
        BillingInterval interval = BillingInterval.Monthly, CancellationToken ct = default)
    {
        return Task.FromResult($"https://checkout.stripe.com/fake_session_{dealerId}");
    }

    /// <summary>saas-v2 F1: records the last plan change so API tests can assert on it.</summary>
    public static (string SubscriptionId, string PriceId, string PlanCode)? LastPlanChange { get; private set; }

    public Task ChangePlanAsync(string stripeSubscriptionId, string newPriceId, string planCode, CancellationToken ct = default)
    {
        LastPlanChange = (stripeSubscriptionId, newPriceId, planCode);
        return Task.CompletedTask;
    }

    public Task<SubscriptionStatus> GetStatusAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        return Task.FromResult(SubscriptionStatus.Active);
    }

    public Task ResumeSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task ApplyCouponAsync(string stripeSubscriptionId, string couponId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task CancelSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task CancelNowAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task UpdateCustomerEmailAsync(string stripeCustomerId, string email, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task<ExternalSubscription?> FindSubscriptionForDealerAsync(Guid dealerId, CancellationToken ct = default)
    {
        return Task.FromResult<ExternalSubscription?>(null);
    }

    public Task<string> CreateCustomerAsync(Guid dealerId, string email, CancellationToken ct = default)
    {
        return Task.FromResult($"cus_fake_{dealerId}");
    }

    public Task<string> CreatePortalSessionAsync(string stripeCustomerId, CancellationToken ct = default)
    {
        return Task.FromResult($"https://billing.stripe.com/fake_session_{stripeCustomerId}");
    }
}
