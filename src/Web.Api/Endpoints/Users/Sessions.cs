using Application.Users.Sessions;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Users;

/// <summary>saas-v2 F5.4: the caller's own active sessions.</summary>
internal sealed class Sessions : IEndpoint
{
    public sealed record RevokeOthersResponse(int Revoked);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("users/me/sessions", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<IReadOnlyList<UserSessionDto>> result = await sender.Send(new GetMySessionsQuery(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Users)
        .WithName("GetMySessions")
        .Produces<IReadOnlyList<UserSessionDto>>(StatusCodes.Status200OK);

        app.MapDelete("users/me/sessions/{sessionId:guid}", async (Guid sessionId, ISender sender, CancellationToken cancellationToken) =>
        {
            Result result = await sender.Send(new RevokeMySessionCommand(sessionId), cancellationToken);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Users)
        .WithName("RevokeMySession")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("users/me/sessions/revoke-others", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<int> result = await sender.Send(new RevokeOtherSessionsCommand(), cancellationToken);
            return result.Match(n => Results.Ok(new RevokeOthersResponse(n)), CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Users)
        .WithName("RevokeOtherSessions")
        .Produces<RevokeOthersResponse>(StatusCodes.Status200OK);
    }
}
