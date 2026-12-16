using Application.Abstractions.Billing;
using Application.Billing.Entitlements;
using Microsoft.Extensions.Options;

namespace Infrastructure.Billing;

/// <summary>
/// spr PR 1.1 (ADR B1): mirrors <see cref="NoOpSubscriptionGateway"/> — used when billing is disabled
/// (no Stripe secret key configured, e.g. local/CI). Never calls Stripe; returns deterministic stub
/// values for any plan declared in <see cref="StripeOptions.ResolvePlans"/>.
/// </summary>
internal sealed class NoOpPlanCatalog : IPlanCatalog
{
    private readonly StripeOptions _options;

    public NoOpPlanCatalog(IOptions<StripeOptions> options)
    {
        _options = options.Value;
    }

    public string DefaultPlanCode => _options.DefaultPlanCode;

    public bool FeatureGatingEnabled => PlanCatalogConfig.FeatureGatingEnabled(_options);

    public Task<PlanDetails?> GetAsync(string code, CancellationToken ct = default)
    {
        var plans = _options.ResolvePlans();
        if (string.IsNullOrWhiteSpace(code) || !plans.TryGetValue(code, out var plan))
        {
            return Task.FromResult<PlanDetails?>(null);
        }

        bool hasAnnual = !string.IsNullOrWhiteSpace(plan.AnnualPriceId);
        return Task.FromResult<PlanDetails?>(new PlanDetails(
            code,
            plan.PriceId,
            0,
            "usd",
            "month",
            _options.TrialDays,
            hasAnnual ? plan.AnnualPriceId : null,
            hasAnnual ? 0 : null,
            hasAnnual ? "usd" : null,
            plan.SortOrder));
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

    /// <summary>Billing disabled (no-op): always unlimited — never calls Stripe, never blocks local/CI usage.</summary>
    public Task<PlanLimits?> GetEntitlementsAsync(string code, CancellationToken ct = default) =>
        Task.FromResult<PlanLimits?>(null);

    /// <summary>Billing disabled (no-op): mirrors the config-only lookup so local/CI dev can still exercise feature gating.</summary>
    public Task<IReadOnlyList<string>> GetFeaturesAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(PlanCatalogConfig.GetFeatures(_options, code));
}
