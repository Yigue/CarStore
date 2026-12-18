using Application.Support.SupportAccess;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Dealers.SupportAccess;

/// <summary>F6.2: the dealer lists its support-access grants (Configuración → Acceso de soporte).</summary>
internal sealed class GetSupportAccessGrants : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("dealer/support-access", async (ISender sender, CancellationToken ct) =>
        {
            Result<IReadOnlyList<SupportAccessGrantDto>> result = await sender.Send(new GetSupportAccessGrantsQuery(), ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .HasPermission("CanManageSettings")
        .WithTags(Tags.DealerSettings)
        .WithName("GetSupportAccessGrants")
        .Produces<IReadOnlyList<SupportAccessGrantDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}

/// <summary>F6.2: the dealer consents to read-only CarStore support access for 1–72 hours (default 24).</summary>
internal sealed class GrantSupportAccess : IEndpoint
{
    public sealed record Request(int DurationHours = 24, string Reason = "");

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("dealer/support-access", async (Request request, ISender sender, CancellationToken ct) =>
        {
            var command = new GrantSupportAccessCommand(request.DurationHours, request.Reason);
            Result<SupportAccessGrantDto> result = await sender.Send(command, ct);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .HasPermission("CanManageSettings")
        .WithTags(Tags.DealerSettings)
        .WithName("GrantSupportAccess")
        .Produces<SupportAccessGrantDto>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict);
    }
}

/// <summary>F6.2: the dealer revokes a grant at any time.</summary>
internal sealed class RevokeSupportAccess : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("dealer/support-access/{grantId:guid}/revoke", async (Guid grantId, ISender sender, CancellationToken ct) =>
        {
            Result result = await sender.Send(new RevokeSupportAccessCommand(grantId), ct);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .HasPermission("CanManageSettings")
        .WithTags(Tags.DealerSettings)
        .WithName("RevokeSupportAccess")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
