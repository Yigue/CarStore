using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;

namespace Application.Billing.Commands.ChangeSubscriptionPlan;

/// <summary>
/// saas-v2 F1: self-service plan change for the authenticated dealer (upgrade, downgrade, or switch
/// between monthly and annual). The dealer comes from the tenant context, never from the payload.
/// </summary>
public sealed record ChangeSubscriptionPlanCommand(string PlanCode, BillingInterval Interval) : ICommand<ChangeSubscriptionPlanResponse>;

public sealed record ChangeSubscriptionPlanResponse(string PlanCode, BillingInterval Interval);
