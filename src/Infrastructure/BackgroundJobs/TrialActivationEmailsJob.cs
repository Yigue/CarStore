using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Notifications;
using Application.Onboarding;
using Application.Trial;
using Domain.Billing;
using Domain.Notifications;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Quartz;
using SharedKernel;

namespace Infrastructure.BackgroundJobs;

/// <summary>
/// saas-v2 F4.5: hourly sweep over trialing dealers. On day 1, 3 and 7 of the trial, a dealer whose onboarding is
/// still incomplete gets one email per admin plus an in-app notice. Idempotent per (dealer, day).
/// <para>
/// Order matters: emails go out BEFORE the notice is stored. If SMTP fails, nothing is saved and the next hourly run
/// retries the same day. The cost is that an admin may receive a duplicate if one send succeeds and a later one fails.
/// </para>
/// </summary>
[DisallowConcurrentExecution]
public sealed class TrialActivationEmailsJob(
    IApplicationDbContext context,
    NotificationPublisher publisher,
    IEmailService emailService,
    IDateTimeProvider clock,
    ILogger<TrialActivationEmailsJob> logger) : IJob
{
    private const string ManageSettingsPermission = "CanManageSettings";

    public async Task Execute(IJobExecutionContext jobContext)
    {
        CancellationToken ct = jobContext.CancellationToken;
        DateTime now = clock.UtcNow;

        // Cross-tenant by design: this job visits every dealer in trial. Each dealer's queries are filtered by its own id.
        var trials = await context.DealerSubscriptions.IgnoreQueryFilters()
            .Where(s => s.Status == SubscriptionStatus.Trialing && s.TrialEndsAt != null && s.TrialEndsAt > now)
            .Select(s => new { s.DealerId, TrialEndsAt = s.TrialEndsAt!.Value })
            .ToListAsync(ct);

        foreach (var trial in trials)
        {
            int? day = TrialActivationPolicy.ActivationDayFor(trial.TrialEndsAt, now);
            if (day is null)
            {
                continue;
            }

            try
            {
                await ProcessAsync(trial.DealerId, day.Value, now, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Trial activation email failed for dealer {DealerId} on day {Day}. Retrying next run.", trial.DealerId, day.Value);
            }
        }
    }

    private async Task ProcessAsync(Guid dealerId, int day, DateTime now, CancellationToken ct)
    {
        string dedupeKey = $"trial-activation:{day}";
        bool alreadySent = await context.Notifications.IgnoreQueryFilters()
            .AnyAsync(n => n.DealerId == dealerId && n.DedupeKey == dedupeKey, ct);
        if (alreadySent)
        {
            return;
        }

        OnboardingChecklistResponse? progress = await OnboardingProgress.ComputeAsync(context, dealerId, ct);
        if (progress is null || progress.IsComplete || progress.Dismissed)
        {
            return;
        }

        string[] pending = progress.Steps.Where(s => !s.Done).Select(s => s.Key).ToArray();

        List<string> recipients = await context.Users.IgnoreQueryFilters()
            .Where(u => u.DealerId == dealerId && u.IsActive &&
                        context.RolePermissions.Any(p => p.RoleId == u.RoleId && p.Permission == ManageSettingsPermission))
            .Select(u => u.Email.Value)
            .ToListAsync(ct);
        if (recipients.Count == 0)
        {
            return;
        }

        (string subject, string body, string inApp) = TrialActivationMessages.Build(day, pending);
        foreach (string email in recipients)
        {
            await emailService.SendEmailAsync(email, subject, body, ct);
        }

        await publisher.PublishAsync(
            dealerId,
            NotificationKinds.TrialActivation,
            subject,
            inApp,
            "/dashboard/configuracion?tab=dealer",
            NotificationAudience.Admins,
            null,
            dedupeKey,
            now,
            ct);

        await context.SaveChangesAsync(ct);
    }
}
