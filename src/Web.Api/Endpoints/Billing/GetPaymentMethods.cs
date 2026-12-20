using Application.Abstractions.Billing;
using Domain.Billing;
using Infrastructure.Billing.MercadoPago;
using Microsoft.Extensions.Options;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Billing;

/// <summary>
/// saas-v2 F2.3/F2.4: anonymous <c>GET /api/v1/billing/payment-methods</c> — which payment providers this
/// deployment can charge through, so the signup/"Suscripción" UI only offers real options. Mercado Pago
/// advertises its own price table (ARS) because its amounts are independent of the Stripe catalog.
/// </summary>
internal sealed class GetPaymentMethods : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("billing/payment-methods", (
            ISubscriptionGatewayResolver gateways,
            IOptions<MercadoPagoOptions> mercadoPago) =>
        {
            var methods = new List<PaymentMethodResponse>();
            if (gateways.IsAvailable(BillingProvider.Stripe))
            {
                methods.Add(new PaymentMethodResponse(BillingProviders.Stripe, "Tarjeta internacional (Stripe)", null, []));
            }

            if (gateways.IsAvailable(BillingProvider.MercadoPago))
            {
                var options = mercadoPago.Value;
                methods.Add(new PaymentMethodResponse(
                    BillingProviders.MercadoPago,
                    "Mercado Pago",
                    options.CurrencyId,
                    options.Plans
                        .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(p => new MercadoPagoPlanPrice(
                            p.Key,
                            ToMinor(p.Value.MonthlyAmount),
                            p.Value.AnnualAmount is { } annual ? ToMinor(annual) : null))
                        .ToList()));
            }

            return Results.Ok(methods);
        })
        .WithTags("Billing")
        .WithName("GetPaymentMethods")
        .AllowAnonymous()
        .Produces<IReadOnlyList<PaymentMethodResponse>>(StatusCodes.Status200OK);
    }

    private static long ToMinor(decimal amount) => (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
}

public sealed record PaymentMethodResponse(
    string Provider,
    string DisplayName,
    string? Currency,
    IReadOnlyList<MercadoPagoPlanPrice> Plans);

public sealed record MercadoPagoPlanPrice(string PlanCode, long MonthlyAmountMinor, long? AnnualAmountMinor);
