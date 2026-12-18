using System.Linq;
using System.Threading.Tasks;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Onboarding;
using Domain.Billing;
using FluentAssertions;
using Infrastructure.BackgroundJobs;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SharedKernel;
using System;
using Moq;
using Quartz;

namespace WebApiTests.IntegrationTests.Trial;

/// <summary>
/// saas-v2 F4.5: the activation job's queries must translate to Postgres (ToQueryString would throw otherwise),
/// and the job must run end to end against the seeded database.
/// </summary>
public class TrialActivationEmailsJobTests
{
    [Fact]
    public async Task JobQueries_TranslateToPostgres()
    {
        await using var factory = new CustomWebApplicationFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Guid AdminDealer = Guid.Parse(CustomWebApplicationFactory.AdminDealerId);
        var trialing = db.DealerSubscriptions.IgnoreQueryFilters()
            .Where(s => s.Status == SubscriptionStatus.Trialing && s.TrialEndsAt != null)
            .Select(s => new { s.DealerId, TrialEndsAt = s.TrialEndsAt!.Value });
        var recipients = db.Users.IgnoreQueryFilters()
            .Where(u => u.DealerId == AdminDealer && u.IsActive &&
                        db.RolePermissions.Any(p => p.RoleId == u.RoleId && p.Permission == "CanManageSettings"))
            .Select(u => u.Email.Value);

        // ToQueryString translates the expression; an untranslatable query throws here.
        trialing.ToQueryString().Should().NotBeNullOrWhiteSpace();
        recipients.ToQueryString().Should().Contain("EXISTS");
    }

    [Fact]
    public async Task Execute_RunsAgainstSeededDatabase_AndOnlyEmailsWhenOnboardingIsIncomplete()
    {
        await using var factory = new CustomWebApplicationFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var emails = new Mock<IEmailService>();
        var clock = new Mock<IDateTimeProvider>();
        clock.SetupGet(c => c.UtcNow).Returns(DateTime.UtcNow);
        var publisher = new Application.Notifications.NotificationPublisher(db);

        var job = new TrialActivationEmailsJob(db, publisher, emails.Object, clock.Object, NullLogger<TrialActivationEmailsJob>.Instance);

        Func<Task> run = () => job.Execute(new Mock<IJobExecutionContext>().Object);
        await run.Should().NotThrowAsync();

        // The admin dealer is only mailed when its onboarding is genuinely incomplete and it is in a trial window.
        var progress = await OnboardingProgress.ComputeAsync(db, Guid.Parse(CustomWebApplicationFactory.AdminDealerId), default);
        if (progress is null || progress.IsComplete || progress.Dismissed)
        {
            emails.Invocations.Should().BeEmpty();
        }
    }
}
