using Application.Support.SupportAccess;
using Application.Support.SupportAccess.Platform;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Platform;

/// <summary>
/// F6.2: the console opens a dealer. Returns the live support-access grant (null when there is none)
/// so the banner can be shown, and audits the view.
/// </summary>
internal sealed class ViewSupportAccess : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("platform/dealers/{dealerId:guid}/support-access", async (Guid dealerId, ISender sender, CancellationToken ct) =>
        {
            Result<SupportAccessGrantDto?> result = await sender.Send(new ViewSupportAccessCommand(dealerId), ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .HasPermission(Permissions.DealersRead)
        .WithTags(Tags.Platform)
        .WithName("ViewSupportAccess")
        .Produces<SupportAccessGrantDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
