using Domain.Billing;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Abstractions.Billing;

public interface IDealerSubscriptionRepository
{
    Task<DealerSubscription?> GetByDealerIdAsync(Guid dealerId, CancellationToken ct = default);
    Task<DealerSubscription?> GetByStripeCustomerIdAsync(string stripeCustomerId, CancellationToken ct = default);
    /// <summary>saas-v2 F2.3: finds the row by the provider subscription id (Stripe <c>sub_…</c> or MP preapproval id).</summary>
    Task<DealerSubscription?> GetByProviderSubscriptionIdAsync(string subscriptionId, CancellationToken ct = default);
    Task AddAsync(DealerSubscription subscription, CancellationToken ct = default);
    void Update(DealerSubscription subscription);
}
