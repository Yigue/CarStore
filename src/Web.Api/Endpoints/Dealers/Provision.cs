using Application.Abstractions.Billing;
using Application.Dealers.Provision;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Dealers;

/// <summary>
/// Anonymous <c>POST /dealers/provision</c> — atomically creates a new
/// dealer tenant (<c>DealerSettings</c> row) and its first Admin user.
/// The two writes run in a single EF Core transaction; the unique index on
/// <c>HostName</c> is the source of truth so concurrent submissions cannot
/// both succeed.
/// </summary>
internal sealed class Provision : IEndpoint
{
    public sealed record Request(
        string DealerName,
        string Subdomain,
        string AdminEmail,
        string AdminPassword,
        string AdminFirstName,
        string AdminLastName,
        string? AcceptedTermsVersion = null,
        /// <summary>spr PR 3.3 (ADR B10): required by <see cref="CaptchaEndpointFilter"/> — see that filter
        /// for the 400/503 contract on a missing/invalid/unavailable token.</summary>
        string? CaptchaToken = null,
        /// <summary>saas-v2 F1: plan picked on the pricing page. Null → the default plan.</summary>
        string? PlanCode = null,
        /// <summary>saas-v2 F1 (D2): <c>"monthly"</c> (default) or <c>"annual"</c>.</summary>
        string? BillingInterval = null,
        /// <summary>saas-v2 F2.4: <c>"stripe"</c> (default) or <c>"mercadopago"</c>.</summary>
        string? Provider = null) : IHasCaptchaToken;

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("dealers/provision", async (
            Request request,
            HttpContext httpContext,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            if (!BillingIntervals.TryParse(request.BillingInterval, out var interval))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["billingInterval"] = ["El intervalo de facturación debe ser 'monthly' o 'annual'."]
                });
            }

            if (!BillingProviders.TryParse(request.Provider, out var provider))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["provider"] = ["El medio de pago debe ser 'stripe' o 'mercadopago'."]
                });
            }

            var command = new ProvisionDealerCommand(
                DealerName: request.DealerName,
                Subdomain: request.Subdomain,
                AdminEmail: request.AdminEmail,
                AdminPassword: request.AdminPassword,
                AdminFirstName: request.AdminFirstName,
                AdminLastName: request.AdminLastName,
                AcceptedTermsVersion: request.AcceptedTermsVersion,
                AcceptanceIp: httpContext.Connection.RemoteIpAddress?.ToString(),
                AcceptanceUserAgent: httpContext.Request.Headers.UserAgent.ToString(),
                PlanCode: string.IsNullOrWhiteSpace(request.PlanCode) ? null : request.PlanCode.Trim().ToLowerInvariant(),
                CaptchaToken: request.CaptchaToken,
                Interval: interval,
                Provider: provider);

            Result<ProvisionDealerResponse> result = await sender.Send(command, cancellationToken);

            return result.Match(
                response => Results.Created(
                    $"/dealers/{response.DealerId}",
                    response),
                CustomResults.Problem);
        })
        .WithTags(Tags.Dealers)
        .WithName("ProvisionDealer")
        .AllowAnonymous()
        .RequireRateLimiting("public")
        // spr PR 3.3 (ADR B10): runs after the rate limiter (middleware, wraps the whole endpoint) and
        // BEFORE the handler — a missing/invalid/unavailable CAPTCHA token short-circuits here and no
        // DealerSettings/User/DealerSubscription row is ever created.
        .AddEndpointFilter<CaptchaEndpointFilter>()
        .Produces<ProvisionDealerResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .ProducesProblem(StatusCodes.Status500InternalServerError);
    }
}