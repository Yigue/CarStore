using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Billing.Entitlements;
using Domain.Billing;
using SharedKernel;

namespace Application.Billing.Commands.ChangeSubscriptionPlan;

/// <summary>
/// saas-v2 F1: moves the dealer's provider subscription to another plan/interval. Policy:
/// <list type="bullet">
/// <item>The provider prorates both ways (credit for unused time, charge for the new price).</item>
/// <item>A downgrade whose limits are below current usage is refused (<see cref="DowngradePolicy.RejectIfExceeds"/>):
/// the dealer frees vehicles/users/webhooks first, so nothing is ever blocked retroactively (RN-012).</item>
/// <item>Changing to the plan and price the dealer already has is a no-op success.</item>
/// </list>
/// The local row is updated right away; the provider's <c>customer.subscription.updated</c> webhook then
/// confirms it (the price → plan mapping in <c>ApplyBillingEvent</c> keeps both in agreement).
/// </summary>
internal sealed class ChangeSubscriptionPlanCommandHandler(
    IApplicationDbContext context,
    IDealerSubscriptionRepository subscriptionRepository,
    ICurrentTenantService tenantService,
    IPlanCatalog planCatalog,
    IEntitlementService entitlementService,
    ISubscriptionGateway subscriptionGateway) : ICommandHandler<ChangeSubscriptionPlanCommand, ChangeSubscriptionPlanResponse>
{
    public async Task<Result<ChangeSubscriptionPlanResponse>> Handle(ChangeSubscriptionPlanCommand command, CancellationToken cancellationToken)
    {
        if (!tenantService.HasTenant)
        {
            return Result.Failure<ChangeSubscriptionPlanResponse>(DealerSubscriptionErrors.NoChangeableSubscription);
        }

        Guid dealerId = tenantService.DealerId;
        string planCode = command.PlanCode.Trim().ToLowerInvariant();

        if (!planCatalog.IsSellable(planCode))
        {
            return Result.Failure<ChangeSubscriptionPlanResponse>(DealerSubscriptionErrors.UnknownPlanCode);
        }

        string? priceId = planCatalog.GetPriceId(planCode, command.Interval);
        if (priceId is null)
        {
            return Result.Failure<ChangeSubscriptionPlanResponse>(DealerSubscriptionErrors.IntervalUnavailable);
        }

        DealerSubscription? subscription = await subscriptionRepository.GetByDealerIdAsync(dealerId, cancellationToken);

        if (subscription is null ||
            string.IsNullOrWhiteSpace(subscription.StripeSubscriptionId) ||
            subscription.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Trialing))
        {
            return Result.Failure<ChangeSubscriptionPlanResponse>(DealerSubscriptionErrors.NoChangeableSubscription);
        }

        if (subscription.PlanCode == planCode && subscription.PlanId == priceId)
        {
            return new ChangeSubscriptionPlanResponse(planCode, command.Interval);
        }

        PlanLimits? targetLimits = await planCatalog.GetEntitlementsAsync(planCode, cancellationToken);
        IReadOnlyList<PlanUsageLine> report = await entitlementService.GetUsageReportAsync(dealerId, cancellationToken);
        var usage = new PlanUsage(
            UsedOf(report, PlanResource.Vehicles),
            UsedOf(report, PlanResource.Users),
            UsedOf(report, PlanResource.ApiKeys),
            UsedOf(report, PlanResource.Webhooks));

        Result<DowngradeAssessment> assessment =
            PlanEntitlementsEvaluator.EvaluateDowngrade(targetLimits, usage, DowngradePolicy.RejectIfExceeds);
        if (assessment.IsFailure)
        {
            return Result.Failure<ChangeSubscriptionPlanResponse>(assessment.Error);
        }

        await subscriptionGateway.ChangePlanAsync(subscription.StripeSubscriptionId, priceId, planCode, cancellationToken);

        subscription.ChangePlan(planCode, priceId);
        subscriptionRepository.Update(subscription);
        await context.SaveChangesAsync(cancellationToken);

        return new ChangeSubscriptionPlanResponse(planCode, command.Interval);
    }

    private static int UsedOf(IReadOnlyList<PlanUsageLine> report, PlanResource resource) =>
        report.FirstOrDefault(l => l.Resource == resource)?.Used ?? 0;
}
