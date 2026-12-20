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
    private readonly ISubscriptionGatewayResolver _gateways;
    private readonly ICurrentTenantService _tenantService;
    private readonly IPlanCatalog _planCatalog;

    public CreateCheckoutSessionCommandHandler(
        ISubscriptionGatewayResolver gateways,
        ICurrentTenantService tenantService,
        IPlanCatalog planCatalog)
    {
        _gateways = gateways;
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
        if (!_gateways.IsAvailable(request.Provider))
        {
            return Result.Failure<CheckoutSessionResponse>(CheckoutErrors.ProviderUnavailable);
        }

        // Stripe keeps its catalog check; Mercado Pago validates against its own price table.
        bool sellable = request.Provider == BillingProvider.Stripe
            ? _planCatalog.IsSellable(planCode)
            : _gateways.SupportsPlan(request.Provider, planCode, request.Interval);
        if (!sellable)
        {
            return Result.Failure<CheckoutSessionResponse>(DealerSubscriptionErrors.UnknownPlanCode);
        }

        var checkoutUrl = await _gateways.For(request.Provider).CreateCheckoutSessionAsync(
            request.DealerId, request.Email, planCode, CheckoutReturn.None, request.Interval, cancellationToken);
        return Result.Success(new CheckoutSessionResponse(checkoutUrl));
    }
}

internal static class CheckoutErrors
{
    public static readonly Error ProviderUnavailable = Error.Problem(
        "Billing.ProviderUnavailable",
        "El medio de pago elegido no está disponible en este momento.");

    public static readonly Error DealerMismatch = Error.Forbidden(
        "Billing.DealerMismatch",
        "El checkout solo puede crearse para el dealer autenticado.");
}
