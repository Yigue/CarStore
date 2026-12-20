using Application.Abstractions.Messaging;
using System;

namespace Application.Billing.Queries.GetSubscriptionStatus;

public sealed record GetSubscriptionStatusQuery(Guid DealerId) : IQuery<SubscriptionDto>;

public sealed record SubscriptionDto(
    string Status,
    DateTime? TrialEndsAt,
    DateTime CurrentPeriodEnd,
    string ReactivationUrl,
    string PlanName,
    /// <summary>saas-v2 F1: current plan code (e.g. <c>basico</c>).</summary>
    string? PlanCode = null,
    /// <summary>saas-v2 F1: <c>monthly</c> or <c>annual</c>.</summary>
    string? BillingInterval = null,
    /// <summary>saas-v2 F1: true once a provider subscription exists, i.e. the plan can be changed in place.</summary>
    bool CanChangePlan = false,
    /// <summary>saas-v2 F2.3: <c>stripe</c> or <c>mercadopago</c> — who bills this dealer (drives the UI copy and links).</summary>
    string Provider = "stripe");
