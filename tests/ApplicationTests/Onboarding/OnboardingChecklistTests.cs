using Application.Abstractions.Tenancy;
using Application.Onboarding;
using Domain.DealerSettings;
using Domain.Integrations;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;
using DealerSettingsEntity = Domain.DealerSettings.DealerSettings;

namespace Application.UnitTests.Onboarding;

/// <summary>saas-v2 F4.1: the checklist is derived from real data plus two stored flags.</summary>
public sealed class OnboardingChecklistTests
{
    private static readonly Guid DealerId = Guid.Parse("aaaa0000-0000-0000-0000-0000000000f4");
    private static readonly Guid OtherDealerId = Guid.Parse("bbbb0000-0000-0000-0000-0000000000f4");
    private static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static TestApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestApplicationDbContext(options, DealerId);
    }

    private static ICurrentTenantService Tenant(Guid dealerId) =>
        Mock.Of<ICurrentTenantService>(t => t.DealerId == dealerId && t.HasTenant == (dealerId != Guid.Empty));

    private static IDateTimeProvider Clock() => Mock.Of<IDateTimeProvider>(c => c.UtcNow == Now);

    private static DealerSettingsEntity Seed(TestApplicationDbContext context)
    {
        var settings = new DealerSettingsEntity(DealerId, "Autos Sur", "admin@sur.com");
        context.DealerSettings.Add(settings);
        context.Users.Add(new User(DealerId, "admin@sur.com", "Ana", "Sur", "hash", Guid.NewGuid()));
        context.SaveChanges();
        return settings;
    }

    private static async Task<OnboardingChecklistResponse> Checklist(TestApplicationDbContext context)
    {
        Result<OnboardingChecklistResponse> result = await new GetOnboardingChecklistQueryHandler(context, Tenant(DealerId))
            .Handle(new GetOnboardingChecklistQuery(), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    private static bool Done(OnboardingChecklistResponse r, string key) => r.Steps.Single(s => s.Key == key).Done;

    [Fact]
    public async Task NewDealer_HasNothingDone_InTheDocumentedOrder()
    {
        using TestApplicationDbContext context = CreateContext();
        Seed(context);

        OnboardingChecklistResponse checklist = await Checklist(context);

        checklist.Steps.Select(s => s.Key).Should().Equal(
            OnboardingSteps.Branding, OnboardingSteps.FirstCarWithPhotos, OnboardingSteps.InviteUser,
            OnboardingSteps.ConnectIntegration, OnboardingSteps.VisitPublicSite);
        checklist.CompletedCount.Should().Be(0);
        checklist.TotalCount.Should().Be(5);
        checklist.IsComplete.Should().BeFalse();
        checklist.Dismissed.Should().BeFalse();
    }

    [Fact]
    public async Task Steps_FollowTheDealersOwnData()
    {
        using TestApplicationDbContext context = CreateContext();
        DealerSettingsEntity settings = Seed(context);
        settings.UpdateVisual("https://cdn/logo.png", "#000000", "#ffffff", null);
        context.Users.Add(new User(DealerId, "vendedor@sur.com", "Vic", "Sur", "hash", Guid.NewGuid()));
        context.DealerIntegrations.Add(DealerIntegration.Connect(DealerId, "mercadolibre", "enc", null, null, Now));
        await context.SaveChangesAsync();

        OnboardingChecklistResponse checklist = await Checklist(context);

        Done(checklist, OnboardingSteps.Branding).Should().BeTrue();
        Done(checklist, OnboardingSteps.InviteUser).Should().BeTrue();
        Done(checklist, OnboardingSteps.ConnectIntegration).Should().BeTrue();
        Done(checklist, OnboardingSteps.FirstCarWithPhotos).Should().BeFalse();
        checklist.CompletedCount.Should().Be(3);
    }

    [Fact]
    public async Task PendingInvitation_CountsAsInvitingAUser()
    {
        using TestApplicationDbContext context = CreateContext();
        Seed(context);
        context.UserActionTokens.Add(UserActionToken.Issue(
            [], UserActionPurpose.Invitation, DealerId, "nuevo@sur.com", new string('a', 64), null, null, null, Now));
        await context.SaveChangesAsync();

        Done(await Checklist(context), OnboardingSteps.InviteUser).Should().BeTrue();
    }

    [Fact]
    public async Task AnotherDealersData_DoesNotCount()
    {
        using TestApplicationDbContext context = CreateContext();
        Seed(context);
        context.DealerIntegrations.Add(DealerIntegration.Connect(OtherDealerId, "mercadolibre", "enc", null, null, Now));
        await context.SaveChangesAsync();

        Done(await Checklist(context), OnboardingSteps.ConnectIntegration).Should().BeFalse();
    }

    [Fact]
    public async Task PublicSiteVisit_AndDismiss_AreStoredOnce()
    {
        using TestApplicationDbContext context = CreateContext();
        DealerSettingsEntity settings = Seed(context);
        var handler = new RecordOnboardingActionCommandHandler(context, Tenant(DealerId), Clock());

        (await handler.Handle(new RecordOnboardingActionCommand(OnboardingAction.PublicSiteVisited), CancellationToken.None))
            .IsSuccess.Should().BeTrue();
        (await handler.Handle(new RecordOnboardingActionCommand(OnboardingAction.Dismiss), CancellationToken.None))
            .IsSuccess.Should().BeTrue();

        settings.MarkOnboardingPublicSiteVisited(Now.AddDays(1));
        settings.OnboardingPublicSiteVisitedAtUtc.Should().Be(Now);

        OnboardingChecklistResponse checklist = await Checklist(context);
        Done(checklist, OnboardingSteps.VisitPublicSite).Should().BeTrue();
        checklist.Dismissed.Should().BeTrue();
    }

    [Fact]
    public async Task WithoutTenant_Fails()
    {
        using TestApplicationDbContext context = CreateContext();

        Result<OnboardingChecklistResponse> query = await new GetOnboardingChecklistQueryHandler(context, Tenant(Guid.Empty))
            .Handle(new GetOnboardingChecklistQuery(), CancellationToken.None);
        Result command = await new RecordOnboardingActionCommandHandler(context, Tenant(Guid.Empty), Clock())
            .Handle(new RecordOnboardingActionCommand(OnboardingAction.Dismiss), CancellationToken.None);

        query.Error.Should().Be(OnboardingErrors.TenantRequired);
        command.Error.Should().Be(OnboardingErrors.TenantRequired);
    }

    [Fact]
    public async Task MissingSettings_IsNotFound()
    {
        using TestApplicationDbContext context = CreateContext();

        Result<OnboardingChecklistResponse> result = await new GetOnboardingChecklistQueryHandler(context, Tenant(DealerId))
            .Handle(new GetOnboardingChecklistQuery(), CancellationToken.None);

        result.Error.Should().Be(DealerSettingsErrors.NotFound);
    }
}
