using Application.Abstractions.Billing;
using Application.Billing.Entitlements;
using Infrastructure.Caching;
using Microsoft.Extensions.Options;
using Stripe;

namespace Infrastructure.Billing;

/// <summary>
/// spr PR 1.1 (ADR B1, D1): reads the live price from Stripe and caches it 1h in <see cref="ICacheService"/>
/// (same pattern as <c>PermissionProvider</c>/<c>CachedBrandService</c>) — the landing/checkout/provisioning
/// never need to call Stripe directly. saas-v2 F1: several plans, each with an optional annual price.
/// </summary>
internal sealed class StripePlanCatalog : IPlanCatalog
{
    private readonly IStripeClient _stripeClient;
    private readonly ICacheService _cacheService;
    private readonly StripeOptions _options;

    public StripePlanCatalog(IStripeClient stripeClient, ICacheService cacheService, IOptions<StripeOptions> options)
    {
        _stripeClient = stripeClient;
        _cacheService = cacheService;
        _options = options.Value;
    }

    public string DefaultPlanCode => _options.DefaultPlanCode;

    public bool FeatureGatingEnabled => PlanCatalogConfig.FeatureGatingEnabled(_options);

    public async Task<PlanDetails?> GetAsync(string code, CancellationToken ct = default)
    {
        var plans = _options.ResolvePlans();
        if (string.IsNullOrWhiteSpace(code) || !plans.TryGetValue(code, out var plan))
        {
            return null;
        }

        var cacheKey = CacheKeys.BillingPlan(code);
        var cached = await _cacheService.GetAsync<PlanDetails>(cacheKey, ct);
        if (cached is not null && cached.PriceId == plan.PriceId && cached.AnnualPriceId == NullIfBlank(plan.AnnualPriceId))
        {
            return cached;
        }

        var priceService = new PriceService(_stripeClient);
        var price = await priceService.GetAsync(plan.PriceId, cancellationToken: ct);

        Price? annual = null;
        if (!string.IsNullOrWhiteSpace(plan.AnnualPriceId))
        {
            annual = await priceService.GetAsync(plan.AnnualPriceId, cancellationToken: ct);
        }

        var details = new PlanDetails(
            code,
            plan.PriceId,
            price.UnitAmount ?? 0,
            price.Currency ?? "usd",
            price.Recurring?.Interval ?? "month",
            _options.TrialDays,
            NullIfBlank(plan.AnnualPriceId),
            annual?.UnitAmount,
            annual?.Currency,
            plan.SortOrder);

        await _cacheService.SetAsync(cacheKey, details, CacheTTL.BillingPlan, ct);
        return details;
    }

    public async Task<IReadOnlyList<PlanDetails>> GetAllAsync(CancellationToken ct = default)
    {
        var result = new List<PlanDetails>();

        foreach (var code in PlanCatalogConfig.OrderedCodes(_options))
        {
            var details = await GetAsync(code, ct);
            if (details is not null)
            {
                result.Add(details);
            }
        }

        return result;
    }

    public bool IsSellable(string code) =>
        !string.IsNullOrWhiteSpace(code) && _options.ResolvePlans().ContainsKey(code);

    public string? GetPriceId(string code, BillingInterval interval) =>
        PlanCatalogConfig.GetPriceId(_options, code, interval);

    public string? FindPlanCodeByPriceId(string? priceId) =>
        PlanCatalogConfig.FindPlanCodeByPriceId(_options, priceId);

    /// <summary>
    /// sfc A3.1 (A1, A21, RN-011): config-only (no Stripe call) — a plan with no configured
    /// <see cref="StripePlanOptions.Limits"/> section returns null (fail-open, unlimited).
    /// </summary>
    public Task<PlanLimits?> GetEntitlementsAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(PlanCatalogConfig.GetLimits(_options, code));

    /// <summary>sfc A3.2 (A2, A24, RN-020, RN-021): config-only — an unconfigured plan unlocks nothing.</summary>
    public Task<IReadOnlyList<string>> GetFeaturesAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(PlanCatalogConfig.GetFeatures(_options, code));

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
