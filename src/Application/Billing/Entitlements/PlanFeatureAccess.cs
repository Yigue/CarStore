using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Billing.Entitlements;

/// <summary>
/// saas-v2 F1: handler-level counterpart of <c>RequireFeatureFilter</c>, for rules that depend on the
/// request (e.g. the FIRST branch is free on every plan, only additional ones need
/// <see cref="PlanFeatures.MultiBranch"/>). Same semantics as the filter: no feature configured on any
/// plan → gating off.
/// </summary>
public static class PlanFeatureAccess
{
    public static Error FeatureUnavailable(string feature) => Error.Forbidden(
        "plan.feature_unavailable",
        $"Tu plan actual no incluye la funcionalidad '{feature}'.");

    public static async Task<bool> HasFeatureAsync(
        IApplicationDbContext context,
        IPlanCatalog planCatalog,
        Guid dealerId,
        string feature,
        CancellationToken ct)
    {
        if (!planCatalog.FeatureGatingEnabled)
        {
            return true;
        }

        string? planCode = await context.DealerSubscriptions
            .Where(s => s.DealerId == dealerId)
            .Select(s => s.PlanCode)
            .FirstOrDefaultAsync(ct);

        IReadOnlyList<string> features = await planCatalog.GetFeaturesAsync(planCode ?? planCatalog.DefaultPlanCode, ct);
        return features.Any(f => string.Equals(f, feature, StringComparison.OrdinalIgnoreCase));
    }
}
