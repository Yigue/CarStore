using Application.Users.Login;
using Application.Users.TwoFactor;
using MediatR;
using SharedKernel;
using Web.Api.Extensions;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.Users;

/// <summary>saas-v2 F5.1: TOTP two-factor authentication — login step 2 and self-service management.</summary>
internal sealed class TwoFactor : IEndpoint
{
    public sealed record LoginRequest(string TwoFactorToken, string Code);

    public sealed record CodeRequest(string Code);

    public sealed record DisableRequest(string Password, string Code);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("auth/login/2fa", async (LoginRequest request, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<LoginResult> result = await sender.Send(
                new CompleteTwoFactorLoginCommand(request.TwoFactorToken, request.Code), cancellationToken);
            return result.Match(LoginResponses.ToHttp, CustomResults.Problem);
        })
        .WithTags(Tags.Users)
        .WithName("CompleteTwoFactorLogin")
        .AllowAnonymous()
        .RequireRateLimiting("login")
        .Produces<object>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status429TooManyRequests);

        app.MapGet("users/me/2fa", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<TwoFactorStatusResponse> result = await sender.Send(new GetTwoFactorStatusQuery(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Users)
        .WithName("GetTwoFactorStatus")
        .Produces<TwoFactorStatusResponse>(StatusCodes.Status200OK);

        app.MapPost("users/me/2fa/setup", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<TwoFactorSetupResponse> result = await sender.Send(new BeginTwoFactorSetupCommand(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.Users)
        .WithName("BeginTwoFactorSetup")
        .Produces<TwoFactorSetupResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("users/me/2fa/enable", async (CodeRequest request, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<RecoveryCodesResponse> result = await sender.Send(new ConfirmTwoFactorSetupCommand(request.Code), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .RequireRateLimiting("login")
        .WithTags(Tags.Users)
        .WithName("EnableTwoFactor")
        .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("users/me/2fa/disable", async (DisableRequest request, ISender sender, CancellationToken cancellationToken) =>
        {
            Result result = await sender.Send(new DisableTwoFactorCommand(request.Password, request.Code), cancellationToken);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .RequireAuthorization()
        .RequireRateLimiting("login")
        .WithTags(Tags.Users)
        .WithName("DisableTwoFactor")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest);

        app.MapPost("users/me/2fa/recovery-codes", async (CodeRequest request, ISender sender, CancellationToken cancellationToken) =>
        {
            Result<RecoveryCodesResponse> result = await sender.Send(new RegenerateRecoveryCodesCommand(request.Code), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .RequireRateLimiting("login")
        .WithTags(Tags.Users)
        .WithName("RegenerateRecoveryCodes")
        .Produces<RecoveryCodesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
