using Application.Webhooks.Deliveries;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Webhooks;

/// <summary>Auditoría M4 (F3.7): "últimas entregas" de una suscripción, para diagnosticar un endpoint caído.</summary>
internal sealed class Deliveries : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("webhooks/{id:guid}/deliveries", async (Guid id, ISender sender, CancellationToken ct) =>
        {
            Result<List<WebhookDeliveryResponse>> result = await sender.Send(new ListWebhookDeliveriesQuery(id), ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .HasPermission(Permissions.WebhooksManage)
        .WithTags(Tags.Webhooks)
        .WithName("ListWebhookDeliveries")
        .Produces<List<WebhookDeliveryResponse>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
