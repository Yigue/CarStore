using Application.Abstractions.Data;
using Domain.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Text.Json;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2: <c>POST webhooks/mercadopago</c>. Authenticates by HMAC signature (never by IP), parks a
/// minimal envelope in the outbox and answers 200 immediately — the heavy lifting (re-fetching the resource
/// from MP, applying it) happens in <c>ProcessMercadoPagoWebhooksJob</c>, so MP's short delivery timeout
/// can never cause lost or duplicated work. Unsupported topics are acknowledged and dropped.
/// </summary>
public static class MercadoPagoWebhookEndpoint
{
    public const string OutboxType = "MercadoPagoRaw";

    public static IEndpointRouteBuilder MapMercadoPagoWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost("webhooks/mercadopago", async (
            HttpContext context,
            [FromServices] IApplicationDbContext dbContext,
            [FromServices] IOptions<MercadoPagoOptions> options,
            [FromServices] TimeProvider clock,
            [FromServices] ILogger<MercadoPagoWebhookEndpointLogger> logger) =>
        {
            var opts = options.Value;
            if (!opts.IsEnabled)
            {
                return Results.NotFound();
            }

            // MP puts the topic/id in the query string (and, for v2 webhooks, mirrors them in the body).
            string? type = context.Request.Query["type"].ToString();
            if (string.IsNullOrEmpty(type))
            {
                type = context.Request.Query["topic"].ToString();
            }

            string? dataId = context.Request.Query["data.id"].ToString();
            string? action = null;

            if (context.Request.ContentLength is > 64 * 1024)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            try
            {
                if (context.Request.ContentLength is > 0)
                {
                    using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (string.IsNullOrEmpty(type) && root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String)
                        {
                            type = t.GetString();
                        }

                        if (root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String)
                        {
                            action = a.GetString();
                        }

                        if (string.IsNullOrEmpty(dataId) && root.TryGetProperty("data", out var d) &&
                            d.ValueKind == JsonValueKind.Object && d.TryGetProperty("id", out var i))
                        {
                            dataId = i.ValueKind == JsonValueKind.String ? i.GetString() : i.ToString();
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // A malformed body can still carry a valid signature; fall through and validate what we have.
                logger.LogWarning("Mercado Pago webhook body is not valid JSON.");
            }

            var outcome = MercadoPagoSignatureVerifier.Verify(
                context.Request.Headers["x-signature"].ToString(),
                context.Request.Headers["x-request-id"].ToString(),
                dataId,
                opts.WebhookSecret,
                clock.GetUtcNow(),
                TimeSpan.FromSeconds(opts.SignatureToleranceSeconds));

            if (outcome != MercadoPagoSignatureVerifier.Outcome.Valid)
            {
                logger.LogWarning("Mercado Pago webhook rejected: {Outcome}.", outcome);
                return Results.BadRequest("Invalid signature.");
            }

            if (string.IsNullOrEmpty(dataId) || !MercadoPagoBillingEventTranslator.IsSupportedTopic(type))
            {
                logger.LogInformation("Mercado Pago webhook of topic {Type} acknowledged and ignored.", type);
                return Results.Ok();
            }

            var envelope = new MercadoPagoNotification(type!, dataId, action, context.Request.Headers["x-request-id"].ToString());
            dbContext.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                Type = OutboxType,
                Content = JsonSerializer.Serialize(envelope),
                OccurredOnUtc = DateTime.UtcNow
            });

            try
            {
                await dbContext.SaveChangesAsync(context.RequestAborted);
            }
            catch (Exception ex)
            {
                // Never leak internals to an anonymous caller; a 500 makes MP redeliver, which is what we want.
                logger.LogError(ex, "Could not store Mercado Pago notification.");
                return Results.Problem(statusCode: StatusCodes.Status500InternalServerError);
            }

            return Results.Ok();
        })
        .AllowAnonymous()
        .WithName("MercadoPagoWebhook")
        .WithTags("Billing");

        return app;
    }
}

public sealed class MercadoPagoWebhookEndpointLogger { }
