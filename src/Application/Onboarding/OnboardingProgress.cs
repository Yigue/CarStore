using Application.Abstractions.Data;
using Domain.DealerSettings;
using Domain.Integrations;
using Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Application.Onboarding;

/// <summary>
/// saas-v2 F4.1 / F4.5: the onboarding progress of one dealer, derived from real data. Shared by the checklist
/// query (tenant-scoped) and the activation-email job (no tenant). Every query filters by <c>dealerId</c> explicitly,
/// so bypassing the tenant query filters here cannot leak another dealer's data.
/// </summary>
public static class OnboardingProgress
{
    /// <summary>Returns null when the dealer has no settings row.</summary>
    public static async Task<OnboardingChecklistResponse?> ComputeAsync(
        IApplicationDbContext context,
        Guid dealerId,
        CancellationToken cancellationToken)
    {
        var settings = await context.DealerSettings.IgnoreQueryFilters()
            .Where(s => s.DealerId == dealerId)
            .Select(s => new { s.LogoUrl, s.OnboardingPublicSiteVisitedAtUtc, s.OnboardingDismissedAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (settings is null)
            return null;

        // Through Cars (not CarImages): EF cannot translate the image's own DealerId alongside the Car query filter.
        bool carWithPhotos = await context.Cars.IgnoreQueryFilters()
            .AnyAsync(c => c.DealerId == dealerId && c.Images.Any(), cancellationToken);

        bool invited = await context.Users.IgnoreQueryFilters().CountAsync(u => u.DealerId == dealerId, cancellationToken) > 1
            || await context.UserActionTokens.IgnoreQueryFilters().AnyAsync(
                t => t.DealerId == dealerId && t.Purpose == UserActionPurpose.Invitation, cancellationToken);

        bool integration = await context.DealerIntegrations.IgnoreQueryFilters()
                               .AnyAsync(i => i.DealerId == dealerId && i.Status == IntegrationStatus.Connected, cancellationToken)
                           || await context.WebhookSubscriptions.IgnoreQueryFilters().AnyAsync(w => w.DealerId == dealerId, cancellationToken);

        var steps = new List<OnboardingStepDto>
        {
            new(OnboardingSteps.Branding, !string.IsNullOrWhiteSpace(settings.LogoUrl)),
            new(OnboardingSteps.FirstCarWithPhotos, carWithPhotos),
            new(OnboardingSteps.InviteUser, invited),
            new(OnboardingSteps.ConnectIntegration, integration),
            new(OnboardingSteps.VisitPublicSite, settings.OnboardingPublicSiteVisitedAtUtc is not null),
        };

        int done = steps.Count(s => s.Done);
        return new OnboardingChecklistResponse(steps, done, steps.Count, done == steps.Count, settings.OnboardingDismissedAtUtc is not null);
    }
}
