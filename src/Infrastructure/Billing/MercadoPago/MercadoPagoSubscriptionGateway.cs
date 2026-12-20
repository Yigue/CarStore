using Application.Abstractions.Billing;
using Domain.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2 (ADR C14): Mercado Pago behind <see cref="ISubscriptionGateway"/>, built on preapprovals
/// (recurring subscriptions). Notes that differ from Stripe and are deliberate:
/// <list type="bullet">
/// <item>MP has no "price object": the plan code is the price id, amounts come from <c>MercadoPago:Plans</c>.</item>
/// <item>Checkout = a pending preapproval whose <c>init_point</c> the dealer is redirected to; every write carries an
/// idempotency key (dealer+plan+interval+hour) so a double click or a retried POST cannot create two.</item>
/// <item>MP cannot "cancel at period end": cancelling is immediate at the provider. The local row keeps its paid
/// period (<c>CurrentPeriodEnd</c>) so the UI still shows when access ends.</item>
/// <item>There is no customer portal: payers manage their subscription from their Mercado Pago account.</item>
/// </list>
/// </summary>
public sealed class MercadoPagoSubscriptionGateway : ISubscriptionGateway
{
    public const string ManagementUrl = "https://www.mercadopago.com.ar/subscriptions";

    private readonly IMercadoPagoClient _client;
    private readonly MercadoPagoOptions _options;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MercadoPagoSubscriptionGateway> _logger;
    private readonly TimeProvider _clock;

    public MercadoPagoSubscriptionGateway(
        IMercadoPagoClient client,
        IOptions<MercadoPagoOptions> options,
        IConfiguration configuration,
        TimeProvider clock,
        ILogger<MercadoPagoSubscriptionGateway> logger)
    {
        _client = client;
        _options = options.Value;
        _configuration = configuration;
        _clock = clock;
        _logger = logger;
    }

    public bool SupportsPlan(string planCode, BillingInterval interval) =>
        _options.Plans.TryGetValue(planCode, out var plan) &&
        (interval == BillingInterval.Monthly || plan.AnnualAmount is > 0);

    public async Task<string> CreateCheckoutSessionAsync(Guid dealerId, string dealerEmail, string planCode, CheckoutReturn checkoutReturn,
        BillingInterval interval = BillingInterval.Monthly, CancellationToken ct = default)
    {
        if (!_options.Plans.TryGetValue(planCode, out var plan) || !SupportsPlan(planCode, interval))
        {
            throw new InvalidOperationException($"Plan '{planCode}' ({interval}) is not sold through Mercado Pago.");
        }

        var annual = interval == BillingInterval.Annual;
        var baseUrl = (_configuration["Frontend:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/');
        var hour = _clock.GetUtcNow().ToString("yyyyMMddHH");
        var request = new MpCreatePreapproval(
            Reason: $"CarStore - plan {planCode}",
            ExternalReference: MercadoPagoBillingEventTranslator.BuildExternalReference(dealerId, planCode, interval),
            PayerEmail: dealerEmail,
            Amount: annual ? plan.AnnualAmount!.Value : plan.MonthlyAmount,
            CurrencyId: _options.CurrencyId,
            Frequency: annual ? 12 : 1,
            FrequencyType: "months",
            FreeTrialDays: _options.TrialDays > 0 ? _options.TrialDays : null,
            BackUrl: checkoutReturn.SuccessUrl ?? $"{baseUrl}/dashboard",
            NotificationUrl: _options.NotificationUrl);

        var key = $"checkout:{dealerId:N}:{planCode}:{(annual ? "y" : "m")}:{hour}";
        var preapproval = await _client.CreatePreapprovalAsync(request, key, ct);
        return preapproval.InitPoint
            ?? throw new InvalidOperationException("Mercado Pago did not return a checkout URL (init_point).");
    }

    public async Task ChangePlanAsync(string stripeSubscriptionId, string newPriceId, string planCode, CancellationToken ct = default)
    {
        if (!_options.Plans.TryGetValue(planCode, out var plan))
        {
            throw new InvalidOperationException($"Plan '{planCode}' is not sold through Mercado Pago.");
        }

        var current = await RequireAsync(stripeSubscriptionId, ct);
        var annual = current.FrequencyType.Equals("years", StringComparison.OrdinalIgnoreCase) || current.Frequency >= 12;
        var target = annual && plan.AnnualAmount is > 0 ? plan.AnnualAmount.Value : plan.MonthlyAmount;
        if (current.Amount == target)
        {
            return; // idempotent: already on that price
        }

        await _client.UpdatePreapprovalAsync(stripeSubscriptionId, new MpUpdatePreapproval(Amount: target, CurrencyId: _options.CurrencyId), ct);
    }

    public async Task ResumeSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var current = await RequireAsync(stripeSubscriptionId, ct);
        if (current.Status.Equals("paused", StringComparison.OrdinalIgnoreCase))
        {
            await _client.UpdatePreapprovalAsync(stripeSubscriptionId, new MpUpdatePreapproval(Status: "authorized"), ct);
        }
    }

    public Task ApplyCouponAsync(string stripeSubscriptionId, string couponId, CancellationToken ct = default)
    {
        // MP preapprovals have no coupon concept; the retention offer is a Stripe-only feature.
        _logger.LogInformation("Coupons are not supported by Mercado Pago; ignoring {Coupon} for {Subscription}.", couponId, stripeSubscriptionId);
        return Task.CompletedTask;
    }

    public async Task<SubscriptionStatus> GetStatusAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var pre = await RequireAsync(stripeSubscriptionId, ct);
        return pre.Status.ToLowerInvariant() switch
        {
            "authorized" => SubscriptionStatus.Active,
            "pending" => SubscriptionStatus.Incomplete,
            "paused" => SubscriptionStatus.PastDue,
            _ => SubscriptionStatus.Cancelled
        };
    }

    public Task CancelSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default) =>
        CancelNowAsync(stripeSubscriptionId, ct);

    public async Task CancelNowAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var pre = await _client.GetPreapprovalAsync(stripeSubscriptionId, ct);
        if (pre is null || pre.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return; // idempotent
        }

        await _client.UpdatePreapprovalAsync(stripeSubscriptionId, new MpUpdatePreapproval(Status: "cancelled"), ct);
    }

    public Task UpdateCustomerEmailAsync(string stripeCustomerId, string email, CancellationToken ct = default)
    {
        // The payer email of a preapproval is fixed by MP; receipts go to the payer's own MP account.
        return Task.CompletedTask;
    }

    public Task<string> CreateCustomerAsync(Guid dealerId, string email, CancellationToken ct = default) =>
        Task.FromResult($"mp_pending_{dealerId:N}");

    public async Task<ExternalSubscription?> FindSubscriptionForDealerAsync(Guid dealerId, CancellationToken ct = default)
    {
        foreach (var code in _options.Plans.Keys)
        {
            foreach (var interval in new[] { BillingInterval.Monthly, BillingInterval.Annual })
            {
                var reference = MercadoPagoBillingEventTranslator.BuildExternalReference(dealerId, code, interval);
                var pre = await _client.FindPreapprovalByExternalReferenceAsync(reference, ct);
                if (pre is null)
                {
                    continue;
                }

                var status = pre.Status.Equals("authorized", StringComparison.OrdinalIgnoreCase)
                    ? SubscriptionStatus.Active
                    : pre.Status.Equals("paused", StringComparison.OrdinalIgnoreCase) ? SubscriptionStatus.PastDue : SubscriptionStatus.Incomplete;
                var end = pre.NextPaymentDate ?? pre.LastModified;
                return new ExternalSubscription(pre.PayerId ?? $"mp_payer_{pre.Id}", pre.Id, status, pre.LastModified, end, null, code, BillingProvider.MercadoPago);
            }
        }

        return null;
    }

    public Task<string> CreatePortalSessionAsync(string stripeCustomerId, CancellationToken ct = default) =>
        Task.FromResult(ManagementUrl);

    private async Task<MpPreapproval> RequireAsync(string id, CancellationToken ct) =>
        await _client.GetPreapprovalAsync(id, ct)
        ?? throw new InvalidOperationException($"Mercado Pago subscription {id} was not found.");
}
