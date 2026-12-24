using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Webhooks;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Webhooks.Deliveries;

/// <summary>
/// Auditoría M4 (F3.7): historial de entregas de una suscripción para que el concesionario vea si su sistema recibe
/// los eventos. Las entregas son del tenant actual por el filtro global; una suscripción ajena responde "no encontrada".
/// </summary>
public sealed record ListWebhookDeliveriesQuery(Guid SubscriptionId, int Limit = 50) : IQuery<List<WebhookDeliveryResponse>>;

public sealed record WebhookDeliveryResponse(
    Guid Id,
    string EventType,
    string Status,
    int AttemptCount,
    int? LastStatusCode,
    string? LastError,
    DateTime CreatedAtUtc,
    DateTime? DeliveredAtUtc,
    DateTime NextRetryAtUtc);

internal sealed class ListWebhookDeliveriesQueryHandler(IApplicationDbContext context)
    : IQueryHandler<ListWebhookDeliveriesQuery, List<WebhookDeliveryResponse>>
{
    public async Task<Result<List<WebhookDeliveryResponse>>> Handle(ListWebhookDeliveriesQuery query, CancellationToken cancellationToken)
    {
        bool exists = await context.WebhookSubscriptions.AnyAsync(s => s.Id == query.SubscriptionId, cancellationToken);
        if (!exists)
        {
            return Result.Failure<List<WebhookDeliveryResponse>>(Error.NotFound("Webhooks.NotFound", "No encontramos esa suscripción."));
        }

        int limit = Math.Clamp(query.Limit, 1, 100);
        List<WebhookDeliveryResponse> rows = await context.WebhookDeliveries
            .AsNoTracking()
            .Where(d => d.SubscriptionId == query.SubscriptionId)
            .OrderByDescending(d => d.CreatedAtUtc)
            .Take(limit)
            .Select(d => new WebhookDeliveryResponse(
                d.Id, d.EventType, d.Status.ToString(), d.AttemptCount, d.LastStatusCode, d.LastError,
                d.CreatedAtUtc, d.DeliveredAtUtc, d.NextRetryAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success(rows);
    }
}
