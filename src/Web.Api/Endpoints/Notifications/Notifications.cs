using Application.Notifications;
using Microsoft.AspNetCore.Mvc;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Notifications;

/// <summary>saas-v2 F4.2: the in-app bell. Any signed-in dealer user; what each one sees is scoped by audience.</summary>
internal sealed class Notifications : IEndpoint
{
    public sealed record MarkAllResponse(int Marked);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("notifications", async ([FromQuery] int? limit, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<NotificationListResponse> result = await sender.Send(new ListMyNotificationsQuery(limit ?? 20), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Notifications)
        .WithName("ListMyNotifications")
        .Produces<NotificationListResponse>(StatusCodes.Status200OK);

        app.MapPost("notifications/{id:guid}/read", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
        {
            Result result = await sender.Send(new MarkNotificationReadCommand(id), cancellationToken);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Notifications)
        .WithName("MarkNotificationRead")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("notifications/read-all", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<int> result = await sender.Send(new MarkAllNotificationsReadCommand(), cancellationToken);
            return result.Match(n => Results.Ok(new MarkAllResponse(n)), CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Notifications)
        .WithName("MarkAllNotificationsRead")
        .Produces<MarkAllResponse>(StatusCodes.Status200OK);
    }
}
