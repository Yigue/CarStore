using Application.Abstractions.Billing;
using Domain.Billing;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing;

public class NoOpSubscriptionGateway : ISubscriptionGateway
{
    public Task<string> CreateCheckoutSessionAsync(Guid dealerId, string dealerEmail, string planCode, CheckoutReturn checkoutReturn,
        BillingInterval interval = BillingInterval.Monthly, CancellationToken ct = default)
    {
        return Task.FromResult("https://checkout.stripe.com/noop_session");
    }

    public Task ChangePlanAsync(string stripeSubscriptionId, string newPriceId, string planCode, CancellationToken ct = default)
    {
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
        return Task.FromResult($"cus_noop_{Guid.NewGuid():N}");
    }

    public Task<string> CreatePortalSessionAsync(string stripeCustomerId, CancellationToken ct = default)
    {
        return Task.FromResult("https://billing.stripe.com/noop_session");
    }
}
