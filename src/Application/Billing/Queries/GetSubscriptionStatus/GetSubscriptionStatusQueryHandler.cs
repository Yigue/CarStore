using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Billing;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Billing.Queries.GetSubscriptionStatus;

internal sealed class GetSubscriptionStatusQueryHandler : IQueryHandler<GetSubscriptionStatusQuery, SubscriptionDto>
{
    private readonly IDealerSubscriptionRepository _repository;
    private readonly IApplicationDbContext _context;
    private readonly ISubscriptionGateway _subscriptionGateway;
    private readonly IPlanCatalog? _planCatalog;
    private readonly ISubscriptionGatewayResolver? _gateways;

    public GetSubscriptionStatusQueryHandler(
        IDealerSubscriptionRepository repository,
        IApplicationDbContext context,
        ISubscriptionGateway subscriptionGateway,
        IPlanCatalog? planCatalog = null,
        ISubscriptionGatewayResolver? gateways = null)
    {
        _gateways = gateways;
        _repository = repository;
        _context = context;
        _subscriptionGateway = subscriptionGateway;
        _planCatalog = planCatalog;
    }

    public async Task<Result<SubscriptionDto>> Handle(GetSubscriptionStatusQuery request, CancellationToken cancellationToken)
    {
        var subscription = await _repository.GetByDealerIdAsync(request.DealerId, cancellationToken);

        string status = subscription?.Status.ToString() ?? SubscriptionStatus.PastDue.ToString();
        DateTime? trialEndsAt = subscription?.TrialEndsAt ?? DateTime.UtcNow.AddDays(14);
        DateTime currentPeriodEnd = subscription?.CurrentPeriodEnd ?? DateTime.UtcNow.AddDays(14);
        string planName = "SaaS Monthly Plan";

        // saas-v2 F1: which plan and cadence the dealer is on, for the Suscripción tab.
        string planCode = subscription?.PlanCode ?? _planCatalog?.DefaultPlanCode ?? DealerSubscription.DefaultPlanCode;
        string? annualPriceId = _planCatalog?.GetPriceId(planCode, BillingInterval.Annual);
        string billingInterval = annualPriceId is not null && subscription?.PlanId == annualPriceId
            ? BillingIntervals.Annual
            : BillingIntervals.Monthly;

        string reactivationUrl = string.Empty;
        if (subscription == null ||
            subscription.Status == SubscriptionStatus.Suspended ||
            subscription.Status == SubscriptionStatus.Cancelled ||
            subscription.Status == SubscriptionStatus.PastDue ||
            subscription.Status == SubscriptionStatus.Incomplete)
        {
            var adminUser = await _context.Users
                .Where(u => u.DealerId == request.DealerId && u.RoleId != Guid.Empty)
                .FirstOrDefaultAsync(cancellationToken);

            if (adminUser == null)
            {
                adminUser = await _context.Users
                    .Where(u => u.DealerId == request.DealerId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (adminUser != null)
            {
                try
                {
                    // saas-v2 F2.3: a Mercado Pago dealer reactivates through Mercado Pago, not Stripe.
                    var provider = subscription?.Provider ?? BillingProvider.Stripe;
                    var gateway = _gateways is not null && provider != BillingProvider.Stripe && _gateways.IsAvailable(provider)
                        ? _gateways.For(provider)
                        : _subscriptionGateway;
                    reactivationUrl = await gateway.CreateCheckoutSessionAsync(
                        request.DealerId,
                        adminUser.Email.Value,
                        planCode,
                        CheckoutReturn.None,
                        // Keep the cadence the dealer had: an annual subscriber reactivates on the annual price.
                        billingInterval == BillingIntervals.Annual ? BillingInterval.Annual : BillingInterval.Monthly,
                        cancellationToken);
                }
                catch
                {
                    reactivationUrl = "https://checkout.stripe.com/noop_session";
                }
            }
        }

        return Result.Success(new SubscriptionDto(
            status,
            trialEndsAt,
            currentPeriodEnd,
            reactivationUrl,
            planName,
            planCode,
            billingInterval,
            subscription is { StripeSubscriptionId.Length: > 0, Status: SubscriptionStatus.Active or SubscriptionStatus.Trialing },
            subscription?.Provider == BillingProvider.MercadoPago ? BillingProviders.MercadoPago : BillingProviders.Stripe));
    }
}
