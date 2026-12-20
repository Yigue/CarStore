using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Application.Billing.Entitlements;

namespace Application.Abstractions.Billing;

/// <summary>
/// spr PR 1.1 (SPR-02/BE-BILLING-07, ADR B1, D1): single source of truth for what is sellable today — the
/// landing page, checkout and provisioning all read the same catalog instead of three different hardcoded
/// prices. The Infrastructure implementation reads the live price from the payment provider and caches it.
/// </summary>
public interface IPlanCatalog
{
    /// <summary>Returns the plan's details, or null when <paramref name="code"/> is not sellable.</summary>
    Task<PlanDetails?> GetAsync(string code, CancellationToken ct = default);

    /// <summary>Returns every sellable plan, ordered for display (saas-v2 F1: one or more).</summary>
    Task<IReadOnlyList<PlanDetails>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Pure, I/O-free sellability check (config lookup only — never calls the payment provider). Used to
    /// validate caller-supplied plan codes (e.g. provisioning) without making provider availability a
    /// precondition for a check that is really "is this one of our configured codes".
    /// </summary>
    bool IsSellable(string code);

    /// <summary>
    /// sfc A3.1 (A1, A21, RN-011): config-only lookup (no provider call) of the numeric limits declared
    /// for <paramref name="code"/> — <c>Billing:Plans:{code}:Limits:*</c>. Returns null when the code is
    /// not configured or declares no limits section at all: fail-open, same philosophy as
    /// <see cref="PlanEntitlementsEvaluator"/> (no limits row → unlimited, never an error).
    /// </summary>
    Task<PlanLimits?> GetEntitlementsAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// sfc A3.2 (A2, A24, RN-020, RN-021): config-only lookup of the feature flags included in
    /// <paramref name="code"/> — <c>Billing:Plans:{code}:Features</c>. Returns an empty list when the
    /// code is not configured or declares no features (fail-closed for feature gating: an unknown plan
    /// unlocks nothing, unlike the numeric limits which fail OPEN).
    /// </summary>
    Task<IReadOnlyList<string>> GetFeaturesAsync(string code, CancellationToken ct = default);

    /// <summary>saas-v2 F1: the plan new dealers get when they do not pick one (<c>Stripe:DefaultPlanCode</c>).</summary>
    string DefaultPlanCode { get; }

    /// <summary>
    /// saas-v2 F1: config-only lookup of the provider price for <paramref name="code"/> and
    /// <paramref name="interval"/>. Null when the plan is unknown or is not sold for that interval.
    /// </summary>
    string? GetPriceId(string code, BillingInterval interval);

    /// <summary>
    /// saas-v2 F1: config-only reverse lookup (provider price → plan code), used to keep the local plan
    /// in sync when the provider reports a subscription on a different price. Null when no plan uses it.
    /// </summary>
    string? FindPlanCodeByPriceId(string? priceId);

    /// <summary>
    /// saas-v2 F1: true when at least one plan declares features. Feature gating is only enforced then,
    /// so a deployment that never configured features (legacy single plan) keeps every route open.
    /// </summary>
    bool FeatureGatingEnabled { get; }
}

/// <summary>saas-v2 F1 (D2): billing cadence a dealer can buy a plan at.</summary>
public enum BillingInterval
{
    Monthly = 0,
    Annual = 1
}

/// <summary>Provider-agnostic snapshot of a sellable plan. <see cref="AmountMinor"/> is in minor currency units.</summary>
public sealed record PlanDetails(
    string Code,
    string PriceId,
    long AmountMinor,
    string Currency,
    string Interval,
    int TrialDays,
    string? AnnualPriceId = null,
    long? AnnualAmountMinor = null,
    string? AnnualCurrency = null,
    int SortOrder = 0);

/// <summary>saas-v2 F1: wire format of <see cref="BillingInterval"/> — <c>"monthly"</c> / <c>"annual"</c>.</summary>
public static class BillingIntervals
{
    public const string Monthly = "monthly";
    public const string Annual = "annual";

    /// <summary>Null/blank → monthly. Unknown values fail so a typo never silently bills the wrong cadence.</summary>
    public static bool TryParse(string? value, out BillingInterval interval)
    {
        interval = BillingInterval.Monthly;
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, Monthly, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(value, Annual, StringComparison.OrdinalIgnoreCase))
        {
            interval = BillingInterval.Annual;
            return true;
        }

        return false;
    }
}

/// <summary>saas-v2 F2.3: wire format of <see cref="Domain.Billing.BillingProvider"/> — <c>"stripe"</c> / <c>"mercadopago"</c>.</summary>
public static class BillingProviders
{
    public const string Stripe = "stripe";
    public const string MercadoPago = "mercadopago";

    /// <summary>Null/blank → Stripe (the original provider). Unknown values fail rather than guess a processor.</summary>
    public static bool TryParse(string? value, out Domain.Billing.BillingProvider provider)
    {
        provider = Domain.Billing.BillingProvider.Stripe;
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, Stripe, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(value, MercadoPago, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "mercado_pago", StringComparison.OrdinalIgnoreCase))
        {
            provider = Domain.Billing.BillingProvider.MercadoPago;
            return true;
        }

        return false;
    }
}
