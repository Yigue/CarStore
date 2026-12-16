using Application.Abstractions.Billing;
using Application.Billing.Commands.ChangeSubscriptionPlan;
using Application.Billing.Commands.CreateCheckoutSession;
using SharedKernel;
using System.Collections.Generic;
using System.Threading;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace Infrastructure.Billing;

public static class StripeSubscriptionEndpoints
{
    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder builder)
    {
        // spr PR 1.3 (SPR-06/07, B4): DealerId and Email MUST come from the authenticated token's claims,
        // never from the request body — a caller must never be able to create a checkout session (or
        // route invoices) for another dealer/email by sending it in the payload.
        builder.MapPost("subscriptions/checkout", async (
            HttpContext context,
            ISender sender,
            CheckoutPlanRequest? request) =>
        {
            // saas-v2 F1: optional body { planCode, billingInterval }. No body → default plan, monthly.
            if (!BillingIntervals.TryParse(request?.BillingInterval, out var interval))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["billingInterval"] = ["El intervalo de facturación debe ser 'monthly' o 'annual'."]
                });
            }

            var dealerIdClaim = context.User.FindFirst("dealer_id")?.Value;
            if (string.IsNullOrEmpty(dealerIdClaim) || !Guid.TryParse(dealerIdClaim, out var dealerId))
            {
                return Results.Unauthorized();
            }

            // JwtBearer's default inbound claim mapping rewrites the token's "email" claim to
            // ClaimTypes.Email on deserialization (the same reason LegalAcceptanceGateMiddleware checks
            // both "sub" and ClaimTypes.NameIdentifier for the user id) — check both forms defensively.
            var email = context.User.FindFirst(ClaimTypes.Email)?.Value
                ?? context.User.FindFirst("email")?.Value;
            if (string.IsNullOrEmpty(email))
            {
                return Results.Unauthorized();
            }

            var command = new CreateCheckoutSessionCommand(
                dealerId,
                email,
                string.IsNullOrWhiteSpace(request?.PlanCode) ? null : request.PlanCode.Trim().ToLowerInvariant(),
                interval);
            var result = await sender.Send(command);

            return result.IsSuccess
                ? Results.Ok(new { url = result.Value.Url })
                : Results.BadRequest(result.Error);
        })
        .WithName("CreateCheckoutSession")
        .WithTags("Billing")
        .RequireAuthorization("CanManageSettings");

        // saas-v2 F1: self-service upgrade/downgrade or monthly↔annual switch. The dealer comes from the
        // tenant context (ICurrentTenantService) inside the handler, never from the body.
        builder.MapPost("subscriptions/change-plan", async (
            ChangePlanRequest request,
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

            var result = await sender.Send(new ChangeSubscriptionPlanCommand(request.PlanCode ?? string.Empty, interval), cancellationToken);
            if (result.IsSuccess)
            {
                return Results.Ok(new
                {
                    planCode = result.Value.PlanCode,
                    billingInterval = result.Value.Interval == BillingInterval.Annual ? BillingIntervals.Annual : BillingIntervals.Monthly
                });
            }

            int status = result.Error.Type switch
            {
                ErrorType.Validation => StatusCodes.Status400BadRequest,
                ErrorType.Conflict => StatusCodes.Status409Conflict,
                ErrorType.Forbidden => StatusCodes.Status403Forbidden,
                ErrorType.NotFound => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status400BadRequest
            };
            return Results.Problem(title: result.Error.Code, detail: result.Error.Description, statusCode: status);
        })
        .WithName("ChangeSubscriptionPlan")
        .WithTags("Billing")
        .RequireAuthorization("CanManageSettings")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict);

        builder.MapGet("subscriptions/status", async (
            HttpContext context,
            ISender sender) =>
        {
            var dealerIdClaim = context.User.FindFirst("dealer_id")?.Value;
            if (string.IsNullOrEmpty(dealerIdClaim) || !Guid.TryParse(dealerIdClaim, out var dealerId))
            {
                return Results.Unauthorized();
            }

            var query = new Application.Billing.Queries.GetSubscriptionStatus.GetSubscriptionStatusQuery(dealerId);
            var result = await sender.Send(query);

            return result.IsSuccess
                ? Results.Ok(result.Value)
                : Results.BadRequest(result.Error);
        })
        .WithName("GetSubscriptionStatus")
        .WithTags("Billing");

        builder.MapGet("subscriptions/checkout", (
            Microsoft.Extensions.Options.IOptions<StripeOptions> stripeOptions) =>
        {
            var isConfigured = !string.IsNullOrWhiteSpace(stripeOptions.Value.SecretKey);
            return Results.Ok(new { configured = isConfigured });
        })
        .WithName("CheckStripeConfiguration")
        .WithTags("Billing");

        return builder;
    }
}

public sealed record CreateCheckoutSessionRequest(string Email);

/// <summary>saas-v2 F1: optional checkout body. <c>billingInterval</c> is <c>"monthly"</c> (default) or <c>"annual"</c>.</summary>
public sealed record CheckoutPlanRequest(string? PlanCode, string? BillingInterval);

/// <summary>saas-v2 F1: body of <c>POST subscriptions/change-plan</c>.</summary>
public sealed record ChangePlanRequest(string? PlanCode, string? BillingInterval);
