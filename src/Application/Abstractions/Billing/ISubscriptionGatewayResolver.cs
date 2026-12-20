using Domain.Billing;

namespace Application.Abstractions.Billing;

/// <summary>
/// saas-v2 F2.3: picks the gateway of a given provider. Calls that already know a subscription id keep using
/// <see cref="ISubscriptionGateway"/> (which routes by the stored <see cref="DealerSubscription.Provider"/>);
/// this is for the one decision that has no subscription yet: which provider a NEW checkout goes through.
/// </summary>
public interface ISubscriptionGatewayResolver
{
    /// <summary>False when the provider is not configured in this deployment.</summary>
    bool IsAvailable(BillingProvider provider);

    /// <summary>Config-only: whether <paramref name="planCode"/> can be sold through <paramref name="provider"/>.</summary>
    bool SupportsPlan(BillingProvider provider, string planCode, BillingInterval interval);

    ISubscriptionGateway For(BillingProvider provider);
}
