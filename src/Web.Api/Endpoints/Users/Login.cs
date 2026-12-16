using Application.Users.Login;
using MediatR;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Users;

internal sealed class Login : IEndpoint
{
    public sealed record Request(string Email, string Password);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("users/login", async (Request request, ISender sender, CancellationToken cancellationToken) =>
        {
            var command = new LoginUserCommand(request.Email, request.Password);

            Result<LoginResult> result = await sender.Send(command, cancellationToken);

            return result.Match(LoginResponses.ToHttp, CustomResults.Problem);
        })
        .WithTags(Tags.Users)
        .WithName("LoginUser")
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<object>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status500InternalServerError);
    }
}

/// <summary>Shared by <c>users/login</c> and <c>auth/login/2fa</c> so both answer with the same shapes.</summary>
internal static class LoginResponses
{
    // sfc B6.3 / RN-043: single-dealer users keep the exact { token } shape (regression-critical). A 2+
    // dealer user gets a pending token + the dealer list. saas-v2 F5.1: with 2FA on, the password step
    // answers { twoFactorRequired, twoFactorToken } and nothing else.
    public static IResult ToHttp(LoginResult loginResult)
    {
        if (loginResult.TwoFactorToken is not null)
        {
            return Results.Ok(new { twoFactorRequired = true, twoFactorToken = loginResult.TwoFactorToken });
        }

        return loginResult.Token is not null
            ? Results.Ok(new { token = loginResult.Token })
            : Results.Ok(new
            {
                pendingToken = loginResult.PendingToken,
                availableDealers = loginResult.AvailableDealers
            });
    }
}
