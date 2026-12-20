using Application.Users.Login.GoogleLogin;
using MediatR;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Users;

/// <summary>saas-v2 F5.3: exchanges a Google ID token for a session, under the same rules as the password login.</summary>
internal sealed class GoogleLogin : IEndpoint
{
    public sealed record Request(string IdToken);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("users/login/google", async (Request request, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<Application.Users.Login.LoginResult> result =
                await sender.Send(new GoogleLoginCommand(request.IdToken), cancellationToken);

            return result.Match(LoginResponses.ToHttp, CustomResults.Problem);
        })
        .WithTags(Tags.Users)
        .WithName("LoginWithGoogle")
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<object>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
