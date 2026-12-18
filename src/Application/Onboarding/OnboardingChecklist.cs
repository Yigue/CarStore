using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.DealerSettings;
using Domain.Integrations;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Onboarding;

/// <summary>saas-v2 F4.1: the guided-onboarding steps, in display order. Keys are part of the API contract.</summary>
public static class OnboardingSteps
{
    public const string Branding = "branding";
    public const string FirstCarWithPhotos = "first_car_with_photos";
    public const string InviteUser = "invite_user";
    public const string ConnectIntegration = "connect_integration";
    public const string VisitPublicSite = "visit_public_site";
}

public sealed record OnboardingStepDto(string Key, bool Done);

public sealed record OnboardingChecklistResponse(
    IReadOnlyList<OnboardingStepDto> Steps,
    int CompletedCount,
    int TotalCount,
    bool IsComplete,
    bool Dismissed);

public static class OnboardingErrors
{
    public static readonly Error TenantRequired = Error.Problem(
        "Onboarding.TenantRequired", "El onboarding pertenece a una concesionaria.");
}

/// <summary>
/// Progress is derived from real data (logo set, a car with photos, a second user or a pending invitation,
/// a connected integration or webhook) so it can never drift from what the dealer actually did. Only the two
/// things the data cannot tell — "opened the public site" and "hid the checklist" — are stored on DealerSettings.
/// </summary>
public sealed record GetOnboardingChecklistQuery : IQuery<OnboardingChecklistResponse>;

internal sealed class GetOnboardingChecklistQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant) : IQueryHandler<GetOnboardingChecklistQuery, OnboardingChecklistResponse>
{
    public async Task<Result<OnboardingChecklistResponse>> Handle(GetOnboardingChecklistQuery query, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant || tenant.DealerId == Guid.Empty)
            return Result.Failure<OnboardingChecklistResponse>(OnboardingErrors.TenantRequired);

        Guid dealerId = tenant.DealerId;

        OnboardingChecklistResponse? checklist = await OnboardingProgress.ComputeAsync(context, dealerId, cancellationToken);
        return checklist is null
            ? Result.Failure<OnboardingChecklistResponse>(DealerSettingsErrors.NotFound)
            : checklist;
    }
}

public enum OnboardingAction
{
    PublicSiteVisited,
    Dismiss,
}

public sealed record RecordOnboardingActionCommand(OnboardingAction Action) : ICommand;

internal sealed class RecordOnboardingActionCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IDateTimeProvider clock) : ICommandHandler<RecordOnboardingActionCommand>
{
    public async Task<Result> Handle(RecordOnboardingActionCommand command, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant || tenant.DealerId == Guid.Empty)
            return Result.Failure(OnboardingErrors.TenantRequired);

        Domain.DealerSettings.DealerSettings? settings = await context.DealerSettings
            .SingleOrDefaultAsync(s => s.DealerId == tenant.DealerId, cancellationToken);
        if (settings is null)
            return Result.Failure(DealerSettingsErrors.NotFound);

        if (command.Action == OnboardingAction.PublicSiteVisited)
            settings.MarkOnboardingPublicSiteVisited(clock.UtcNow);
        else
            settings.DismissOnboarding(clock.UtcNow);

        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
