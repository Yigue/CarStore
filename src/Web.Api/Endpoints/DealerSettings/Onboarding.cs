using Application.Onboarding;
using MediatR;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Web.Api.Endpoints.DealerSettings;

/// <summary>saas-v2 F4.1: guided onboarding checklist for the current dealer.</summary>
internal sealed class Onboarding : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("onboarding", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result<OnboardingChecklistResponse> result = await sender.Send(new GetOnboardingChecklistQuery(), cancellationToken);
            return result.Match(Results.Ok, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.DealerSettings)
        .WithName("GetOnboardingChecklist")
        .Produces<OnboardingChecklistResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("onboarding/public-site-visited", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result result = await sender.Send(new RecordOnboardingActionCommand(OnboardingAction.PublicSiteVisited), cancellationToken);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.DealerSettings)
        .WithName("MarkOnboardingPublicSiteVisited")
        .Produces(StatusCodes.Status204NoContent);

        app.MapPost("onboarding/dismiss", async (ISender sender, CancellationToken cancellationToken) =>
        {
            Result result = await sender.Send(new RecordOnboardingActionCommand(OnboardingAction.Dismiss), cancellationToken);
            return result.Match(Results.NoContent, CustomResults.Problem);
        })
        .RequireAuthorization()
        .WithTags(Tags.DealerSettings)
        .WithName("DismissOnboarding")
        .Produces(StatusCodes.Status204NoContent);
    }
}
