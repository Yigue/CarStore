using Application.Abstractions.Billing;
using Application.Billing.Entitlements;

namespace Infrastructure.Billing;

/// <summary>
/// saas-v2 F1: the config-only parts of <see cref="IPlanCatalog"/>, shared by <see cref="StripePlanCatalog"/>
/// and <see cref="NoOpPlanCatalog"/> so the two never disagree on what a plan code or price means.
/// </summary>
internal static class PlanCatalogConfig
{
    public static IEnumerable<string> OrderedCodes(StripeOptions options) =>
        options.ResolvePlans()
            .OrderBy(p => p.Value.SortOrder)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key);

    public static string? GetPriceId(StripeOptions options, string code, BillingInterval interval)
    {
        if (string.IsNullOrWhiteSpace(code) || !options.ResolvePlans().TryGetValue(code, out var plan))
        {
            return null;
        }

        string? priceId = interval == BillingInterval.Annual ? plan.AnnualPriceId : plan.PriceId;
        return string.IsNullOrWhiteSpace(priceId) ? null : priceId;
    }

    public static string? FindPlanCodeByPriceId(StripeOptions options, string? priceId)
    {
        if (string.IsNullOrWhiteSpace(priceId))
        {
            return null;
        }

        foreach (var (code, plan) in options.ResolvePlans())
        {
            if (string.Equals(plan.PriceId, priceId, StringComparison.Ordinal) ||
                string.Equals(plan.AnnualPriceId, priceId, StringComparison.Ordinal))
            {
                return code;
            }
        }

        return null;
    }

    public static bool FeatureGatingEnabled(StripeOptions options) =>
        options.ResolvePlans().Values.Any(p => p.Features.Count > 0);

    public static IReadOnlyList<string> GetFeatures(StripeOptions options, string code)
    {
        if (string.IsNullOrWhiteSpace(code) || !options.ResolvePlans().TryGetValue(code, out var plan))
        {
            return Array.Empty<string>();
        }

        return plan.Features;
    }

    public static PlanLimits? GetLimits(StripeOptions options, string code)
    {
        if (string.IsNullOrWhiteSpace(code) || !options.ResolvePlans().TryGetValue(code, out var plan) || plan.Limits is null)
        {
            return null;
        }

        var limits = plan.Limits;
        return new PlanLimits(limits.MaxVehicles, limits.MaxUsers, limits.MaxApiKeys, limits.MaxWebhooks);
    }
}
