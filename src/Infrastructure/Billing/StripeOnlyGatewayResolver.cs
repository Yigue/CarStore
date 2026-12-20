using Application.Abstractions.Billing;
using Domain.Billing;
using System;

namespace Infrastructure.Billing;

/// <summary>saas-v2 F2.3: resolver for deployments without Mercado Pago — Stripe is the only provider.</summary>
public sealed class StripeOnlyGatewayResolver : ISubscriptionGatewayResolver
{
    private readonly ISubscriptionGateway _gateway;
    private readonly IPlanCatalog _planCatalog;

    public StripeOnlyGatewayResolver(ISubscriptionGateway gateway, IPlanCatalog planCatalog)
    {
        _gateway = gateway;
        _planCatalog = planCatalog;
    }

    public bool IsAvailable(BillingProvider provider) => provider == BillingProvider.Stripe;

    public bool SupportsPlan(BillingProvider provider, string planCode, BillingInterval interval) =>
        provider == BillingProvider.Stripe && _planCatalog.GetPriceId(planCode, interval) is not null;

    public ISubscriptionGateway For(BillingProvider provider) =>
        provider == BillingProvider.Stripe
            ? _gateway
            : throw new InvalidOperationException($"Billing provider {provider} is not configured.");
}
