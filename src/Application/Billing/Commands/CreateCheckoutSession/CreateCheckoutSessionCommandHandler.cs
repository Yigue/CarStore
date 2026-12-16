using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.Billing;
using SharedKernel;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Billing.Commands.CreateCheckoutSession;

internal sealed class CreateCheckoutSessionCommandHandler : ICommandHandler<CreateCheckoutSessionCommand, CheckoutSessionResponse>
{
    private readonly ISubscriptionGateway _subscriptionGateway;
    private readonly ICurrentTenantService _tenantService;
    private readonly IPlanCatalog _planCatalog;

    public CreateCheckoutSessionCommandHandler(
        ISubscriptionGateway subscriptionGateway,
        ICurrentTenantService tenantService,
        IPlanCatalog planCatalog)
    {
        _subscriptionGateway = subscriptionGateway;
        _tenantService = tenantService;
        _planCatalog = planCatalog;
    }

    public async Task<Result<CheckoutSessionResponse>> Handle(CreateCheckoutSessionCommand request, CancellationToken cancellationToken)
    {
        if (!_tenantService.HasTenant || request.DealerId != _tenantService.DealerId)
        {
            return Result.Failure<CheckoutSessionResponse>(CheckoutErrors.DealerMismatch);
        }

        // saas-v2 F1: the caller may pick a plan; it must be one of the configured ones.
        string planCode = string.IsNullOrWhiteSpace(request.PlanCode) ? _planCatalog.DefaultPlanCode : request.PlanCode;
        if (!_planCatalog.IsSellable(planCode))
        {
            return Result.Failure<CheckoutSessionResponse>(DealerSubscriptionErrors.UnknownPlanCode);
        }

        var checkoutUrl = await _subscriptionGateway.CreateCheckoutSessionAsync(
            request.DealerId, request.Email, planCode, CheckoutReturn.None, request.Interval, cancellationToken);
        return Result.Success(new CheckoutSessionResponse(checkoutUrl));
    }
}

internal static class CheckoutErrors
{
    public static readonly Error DealerMismatch = Error.Forbidden(
        "Billing.DealerMismatch",
        "El checkout solo puede crearse para el dealer autenticado.");
}
