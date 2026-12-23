using Application.Abstractions.Billing;
using Domain.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing;

public sealed class StripeSubscriptionGateway : ISubscriptionGateway
{
    private readonly IStripeClient _stripeClient;
    private readonly IDealerSubscriptionRepository _repository;
    private readonly IConfiguration _configuration;
    private readonly StripeOptions _options;
    private readonly IPlanCatalog _planCatalog;

    public StripeSubscriptionGateway(
        IStripeClient stripeClient,
        IDealerSubscriptionRepository repository,
        IConfiguration configuration,
        IOptions<StripeOptions> options,
        IPlanCatalog planCatalog)
    {
        _stripeClient = stripeClient;
        _repository = repository;
        _configuration = configuration;
        _options = options.Value;
        _planCatalog = planCatalog;
    }

    public async Task<string> CreateCustomerAsync(Guid dealerId, string email, CancellationToken ct = default)
    {
        var existing = await _repository.GetByDealerIdAsync(dealerId, ct);
        if (existing != null && !string.IsNullOrWhiteSpace(existing.StripeCustomerId))
        {
            return existing.StripeCustomerId;
        }

        var customerService = new CustomerService(_stripeClient);
        var searchOptions = new CustomerSearchOptions
        {
            Query = $"metadata['dealer_id']:'{dealerId}'"
        };
        
        var searchResult = await customerService.SearchAsync(searchOptions, cancellationToken: ct);
        var existingStripeCustomer = searchResult.FirstOrDefault();
        if (existingStripeCustomer != null)
        {
            return existingStripeCustomer.Id;
        }

        var createOptions = new CustomerCreateOptions
        {
            Email = email,
            Metadata = new Dictionary<string, string>
            {
                { "dealer_id", dealerId.ToString() }
            }
        };

        var customer = await customerService.CreateAsync(createOptions, cancellationToken: ct);
        return customer.Id;
    }

    public async Task<string> CreateCheckoutSessionAsync(Guid dealerId, string dealerEmail, string planCode, CheckoutReturn checkoutReturn,
        BillingInterval interval = BillingInterval.Monthly, CancellationToken ct = default)
    {
        string stripeCustomerId = await CreateCustomerAsync(dealerId, dealerEmail, ct);

        // spr PR 1.1 (ADR B1): resolve the price through the catalog instead of _options.PriceId directly,
        // so the gateway is plan-aware. Falls back to the legacy PriceId if the catalog has nothing for the
        // code (should not happen once StripeOptionsValidator passes, but never block checkout on it).
        // saas-v2 F1: the annual price when asked for and configured; otherwise the monthly one.
        string priceId = _planCatalog.GetPriceId(planCode, interval)
            ?? _planCatalog.GetPriceId(planCode, BillingInterval.Monthly)
            ?? _options.PriceId;

        var sessionService = new SessionService(_stripeClient);
        string baseUrl = (_configuration["Frontend:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/');
        string successUrl = checkoutReturn.SuccessUrl ?? $"{baseUrl}/dashboard?session_id={{CHECKOUT_SESSION_ID}}";
        string cancelUrl = checkoutReturn.CancelUrl ?? $"{baseUrl}/dashboard";

        var options = new SessionCreateOptions
        {
            Customer = stripeCustomerId,
            PaymentMethodTypes = new List<string> { "card" },
            LineItems = new List<SessionLineItemOptions>
            {
                new SessionLineItemOptions
                {
                    Price = priceId,
                    Quantity = 1
                }
            },
            Mode = "subscription",
            // saas-v2 F1 (D2): launch coupons / promotion codes created in the Stripe dashboard.
            AllowPromotionCodes = true,
            SubscriptionData = new SessionSubscriptionDataOptions
            {
                TrialPeriodDays = _options.TrialDays > 0 ? _options.TrialDays : null,
                Metadata = new Dictionary<string, string>
                {
                    { "dealer_id", dealerId.ToString() },
                    { "planCode", planCode }
                }
            },
            Metadata = new Dictionary<string, string>
            {
                { "dealer_id", dealerId.ToString() },
                { "planCode", planCode }
            },
            SuccessUrl = successUrl,
            CancelUrl = cancelUrl
        };

        var session = await sessionService.CreateAsync(options, cancellationToken: ct);
        return session.Url;
    }

    public async Task ChangePlanAsync(string stripeSubscriptionId, string newPriceId, string planCode, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        var subscription = await subscriptionService.GetAsync(stripeSubscriptionId, cancellationToken: ct);
        var item = subscription.Items?.Data?.FirstOrDefault()
            ?? throw new InvalidOperationException($"Subscription {stripeSubscriptionId} has no items to change.");

        var metadata = new Dictionary<string, string>(subscription.Metadata ?? new Dictionary<string, string>())
        {
            ["planCode"] = planCode
        };

        if (item.Price?.Id == newPriceId)
        {
            // Idempotent: same price, only make sure the metadata agrees.
            await subscriptionService.UpdateAsync(stripeSubscriptionId,
                new SubscriptionUpdateOptions { Metadata = metadata }, cancellationToken: ct);
            return;
        }

        var options = new SubscriptionUpdateOptions
        {
            Items = new List<SubscriptionItemOptions>
            {
                new SubscriptionItemOptions { Id = item.Id, Price = newPriceId }
            },
            // Stripe credits the unused time of the old price and charges the new one pro rata.
            ProrationBehavior = "create_prorations",
            // A plan change also undoes a pending cancellation: the dealer is choosing to stay.
            CancelAtPeriodEnd = false,
            Metadata = metadata
        };
        await subscriptionService.UpdateAsync(stripeSubscriptionId, options, cancellationToken: ct);
    }

    public async Task ResumeSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        await subscriptionService.UpdateAsync(stripeSubscriptionId,
            new SubscriptionUpdateOptions { CancelAtPeriodEnd = false }, cancellationToken: ct);
    }

    public async Task ApplyCouponAsync(string stripeSubscriptionId, string couponId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        await subscriptionService.UpdateAsync(stripeSubscriptionId, new SubscriptionUpdateOptions
        {
            Discounts = new List<SubscriptionDiscountOptions> { new() { Coupon = couponId } },
            CancelAtPeriodEnd = false
        }, cancellationToken: ct);
    }

    public async Task CancelSubscriptionAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        var options = new SubscriptionUpdateOptions
        {
            CancelAtPeriodEnd = true
        };
        await subscriptionService.UpdateAsync(stripeSubscriptionId, options, cancellationToken: ct);
    }

    public async Task CancelNowAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        try
        {
            await subscriptionService.CancelAsync(
                stripeSubscriptionId,
                new SubscriptionCancelOptions { InvoiceNow = false, Prorate = false },
                cancellationToken: ct);
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
        {
            // Already cancelled / gone at the provider: the end state is the one we wanted.
        }
    }

    public async Task UpdateCustomerEmailAsync(string stripeCustomerId, string email, CancellationToken ct = default)
    {
        var customerService = new CustomerService(_stripeClient);
        await customerService.UpdateAsync(
            stripeCustomerId,
            new CustomerUpdateOptions { Email = email },
            cancellationToken: ct);
    }

    public async Task<SubscriptionStatus> GetStatusAsync(string stripeSubscriptionId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        var subscription = await subscriptionService.GetAsync(stripeSubscriptionId, cancellationToken: ct);
        return MapStripeStatus(subscription.Status);
    }

    public async Task<ExternalSubscription?> FindSubscriptionForDealerAsync(Guid dealerId, CancellationToken ct = default)
    {
        var subscriptionService = new SubscriptionService(_stripeClient);
        var search = await subscriptionService.SearchAsync(
            new SubscriptionSearchOptions { Query = $"metadata['dealer_id']:'{dealerId}'", Limit = 10 },
            cancellationToken: ct);

        // Most recent live subscription wins; a cancelled one does not count as "confirmed".
        var live = search.Data
            .Where(s => s.Status != "canceled" && s.Status != "incomplete_expired")
            .OrderByDescending(s => s.Created)
            .FirstOrDefault();

        if (live is null)
        {
            return null;
        }

        return new ExternalSubscription(
            live.CustomerId,
            live.Id,
            MapStripeStatus(live.Status),
            live.CurrentPeriodStart,
            live.CurrentPeriodEnd,
            live.TrialEnd,
            live.Items?.Data?.FirstOrDefault()?.Price?.Id);
    }

    public async Task<string> CreatePortalSessionAsync(string stripeCustomerId, CancellationToken ct = default)
    {
        var portalSessionService = new Stripe.BillingPortal.SessionService(_stripeClient);
        string baseUrl = (_configuration["Frontend:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/');

        var options = new Stripe.BillingPortal.SessionCreateOptions
        {
            Customer = stripeCustomerId,
            ReturnUrl = $"{baseUrl}/dashboard/configuracion?tab=dealer"
        };

        var session = await portalSessionService.CreateAsync(options, cancellationToken: ct);
        return session.Url;
    }

    private static SubscriptionStatus MapStripeStatus(string stripeStatus)
    {
        return stripeStatus switch
        {
            "active" => SubscriptionStatus.Active,
            "trialing" => SubscriptionStatus.Trialing,
            "past_due" => SubscriptionStatus.PastDue,
            "unpaid" => SubscriptionStatus.Suspended,
            "canceled" => SubscriptionStatus.Cancelled,
            "incomplete" => SubscriptionStatus.PastDue,
            "incomplete_expired" => SubscriptionStatus.Cancelled,
            _ => SubscriptionStatus.Suspended
        };
    }
}
