using Application.Users.SwitchDealer;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Auth;

/// <summary>sfc B6.3: the dealers the caller can switch to, for the panel's dealer switcher.</summary>
internal sealed class GetMyDealers : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("users/me/dealers", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<MyDealersResponse> result = await sender.Send(new GetMyDealersQuery(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Auth)
        .WithName("GetMyDealers")
        .Produces<MyDealersResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized);
    }
}
