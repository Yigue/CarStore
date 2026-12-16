using Application.Abstractions.Messaging;
using System.Collections.Generic;

namespace Application.Billing.Queries.GetPublicPlans;

/// <summary>
/// spr PR 1.1 (SPR-02/BE-BILLING-07, ADR B1, D1): anonymous query backing <c>GET api/v1/billing/plans</c> —
/// the landing page reads the real Stripe price instead of a hardcoded one (D1: "landing = Stripe").
/// </summary>
public sealed record GetPublicPlansQuery : IQuery<IReadOnlyList<PublicPlanResponse>>;

public sealed record PublicPlanResponse(
    string Code,
    long AmountMinor,
    string Currency,
    string Interval,
    int TrialDays,
    /// <summary>saas-v2 F1 (D2): annual price in minor units; null when the plan is sold monthly only.</summary>
    long? AnnualAmountMinor = null,
    string? AnnualCurrency = null,
    /// <summary>saas-v2 F1: true for the plan new dealers get by default (highlighted on the pricing page).</summary>
    bool IsDefault = false,
    /// <summary>saas-v2 F1: numeric limits; null = unlimited for that resource.</summary>
    PublicPlanLimits? Limits = null,
    /// <summary>saas-v2 F1: feature flags included in the plan (e.g. <c>webhooks</c>, <c>multi_branch</c>).</summary>
    IReadOnlyList<string>? Features = null);

public sealed record PublicPlanLimits(int? MaxVehicles, int? MaxUsers, int? MaxApiKeys, int? MaxWebhooks);
