using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;
using SharedKernel;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Billing.Queries.GetPublicPlans;

internal sealed class GetPublicPlansQueryHandler : IQueryHandler<GetPublicPlansQuery, IReadOnlyList<PublicPlanResponse>>
{
    private readonly IPlanCatalog _planCatalog;

    public GetPublicPlansQueryHandler(IPlanCatalog planCatalog)
    {
        _planCatalog = planCatalog;
    }

    public async Task<Result<IReadOnlyList<PublicPlanResponse>>> Handle(GetPublicPlansQuery request, CancellationToken cancellationToken)
    {
        var plans = await _planCatalog.GetAllAsync(cancellationToken);

        var response = new List<PublicPlanResponse>(plans.Count);
        foreach (var p in plans)
        {
            var limits = await _planCatalog.GetEntitlementsAsync(p.Code, cancellationToken);
            var features = await _planCatalog.GetFeaturesAsync(p.Code, cancellationToken);

            response.Add(new PublicPlanResponse(
                p.Code,
                p.AmountMinor,
                p.Currency,
                p.Interval,
                p.TrialDays,
                p.AnnualAmountMinor,
                p.AnnualCurrency,
                string.Equals(p.Code, _planCatalog.DefaultPlanCode, StringComparison.Ordinal),
                limits is null ? null : new PublicPlanLimits(limits.MaxVehicles, limits.MaxUsers, limits.MaxApiKeys, limits.MaxWebhooks),
                features));
        }

        return Result.Success<IReadOnlyList<PublicPlanResponse>>(response);
    }
}
