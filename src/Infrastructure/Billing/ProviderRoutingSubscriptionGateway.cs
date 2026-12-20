using Application.Abstractions.Billing;
using Domain.Billing;
using Infrastructure.Billing.MercadoPago;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing;

/// <summary>
/// saas-v2 F2.3: the <see cref="ISubscriptionGateway"/> every existing handler already depends on, now
/// provider-aware. Calls that carry a provider subscription/customer id look the owning row up and delegate to
/// that provider's gateway (unknown id → the primary one, i.e. Stripe, preserving legacy behaviour); only
/// <see cref="CreateCheckoutSessionAsync"/>/<see cref="CreateCustomerAsync"/>, which have no row yet, stay on the
/// primary provider — a checkout on another provider goes through <see cref="ISubscriptionGatewayResolver"/>.
/// Registered only when Mercado Pago is enabled, so Stripe-only deployments are byte-for-byte unchanged.
/// </summary>
public sealed class ProviderRoutingSubscriptionGateway : ISubscriptionGateway, ISubscriptionGatewayResolver
{
    private readonly ISubscriptionGateway _primary;
    private readonly MercadoPagoSubscriptionGateway _mercadoPago;
    private readonly IDealerSubscriptionRepository _repository;
    private readonly Func<string, BillingInterval, bool> _primarySupportsPlan;

    public ProviderRoutingSubscriptionGateway(
        ISubscriptionGateway primary,
        MercadoPagoSubscriptionGateway mercadoPago,
        IDealerSubscriptionRepository repository,
        Func<string, BillingInterval, bool> primarySupportsPlan)
    {
        _primary = primary;
        _mercadoPago = mercadoPago;
        _repository = repository;
        _primarySupportsPlan = primarySupportsPlan;
    }

    public bool IsAvailable(BillingProvider provider) => true;

    public bool SupportsPlan(BillingProvider provider, string planCode, BillingInterval interval) =>
        provider == BillingProvider.MercadoPago ? _mercadoPago.SupportsPlan(planCode, interval) : _primarySupportsPlan(planCode, interval);

    public ISubscriptionGateway For(BillingProvider provider) =>
        provider == BillingProvider.MercadoPago ? _mercadoPago : _primary;

    private async Task<ISubscriptionGateway> BySubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        var row = await _repository.GetByProviderSubscriptionIdAsync(subscriptionId, ct);
        return For(row?.Provider ?? BillingProvider.Stripe);
    }

    private async Task<ISubscriptionGateway> ByCustomerAsync(string customerId, CancellationToken ct)
    {
        var row = await _repository.GetByStripeCustomerIdAsync(customerId, ct);
        return For(row?.Provider ?? BillingProvider.Stripe);
    }

    public Task<string> CreateCheckoutSessionAsync(Guid dealerId, string dealerEmail, string planCode, CheckoutReturn checkoutReturn,
        BillingInterval interval = BillingInterval.Monthly, CancellationToken ct = default) =>
        _primary.CreateCheckoutSessionAsync(dealerId, dealerEmail, planCode, checkoutReturn, interval, ct);

    public async Task ChangePlanAsync(string stripeSubscriptionId, string newPriceId, string planCode, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).ChangePlanAsync(stripeSubscriptionId, newPriceId, planCode, ct);

    public async Task ResumeSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).ResumeSubscriptionAsync(stripeSubscriptionId, ct);

    public async Task ApplyCouponAsync(string stripeSubscriptionId, string couponId, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).ApplyCouponAsync(stripeSubscriptionId, couponId, ct);

    public async Task<SubscriptionStatus> GetStatusAsync(string stripeSubscriptionId, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).GetStatusAsync(stripeSubscriptionId, ct);

    public async Task CancelSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).CancelSubscriptionAsync(stripeSubscriptionId, ct);

    public async Task CancelNowAsync(string stripeSubscriptionId, CancellationToken ct = default) =>
        await (await BySubscriptionAsync(stripeSubscriptionId, ct)).CancelNowAsync(stripeSubscriptionId, ct);

    public async Task UpdateCustomerEmailAsync(string stripeCustomerId, string email, CancellationToken ct = default) =>
        await (await ByCustomerAsync(stripeCustomerId, ct)).UpdateCustomerEmailAsync(stripeCustomerId, email, ct);

    public Task<string> CreateCustomerAsync(Guid dealerId, string email, CancellationToken ct = default) =>
        _primary.CreateCustomerAsync(dealerId, email, ct);

    public async Task<ExternalSubscription?> FindSubscriptionForDealerAsync(Guid dealerId, CancellationToken ct = default)
    {
        // Reconciliation heals a pending row: the primary provider first, then Mercado Pago.
        return await _primary.FindSubscriptionForDealerAsync(dealerId, ct)
            ?? await _mercadoPago.FindSubscriptionForDealerAsync(dealerId, ct);
    }

    public async Task<string> CreatePortalSessionAsync(string stripeCustomerId, CancellationToken ct = default) =>
        await (await ByCustomerAsync(stripeCustomerId, ct)).CreatePortalSessionAsync(stripeCustomerId, ct);
}
