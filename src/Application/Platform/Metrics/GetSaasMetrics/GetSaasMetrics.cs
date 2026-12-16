using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Platform.Metrics.GetSaasMetrics;

/// <summary>saas-v2 F6.3: business metrics for the platform console over the last <see cref="WindowDays"/> days.</summary>
public sealed record GetSaasMetricsQuery(int WindowDays = 30) : IQuery<SaasMetricsResponse>;

public sealed record PlanMrr(string PlanCode, int PayingDealers, long MrrMinor);

public sealed record RateMetric(int Numerator, int Denominator, decimal? Rate);

public sealed record CancellationReasonCount(string Reason, int Cancelled, int Retained);

public sealed record SaasMetricsResponse(
    int WindowDays,
    DateTime FromUtc,
    DateTime ToUtc,
    long MrrMinor,
    string Currency,
    IReadOnlyList<PlanMrr> MrrByPlan,
    int PayingDealers,
    int TrialingDealers,
    int Signups,
    RateMetric TrialConversion,
    RateMetric Churn,
    RateMetric Activation,
    IReadOnlyList<CancellationReasonCount> CancellationReasons);

/// <summary>
/// Definitions (kept deliberately simple and documented in the response shape):
/// <list type="bullet">
/// <item>MRR: paying subscriptions (Active or PastDue with a provider subscription), annual prices divided by 12.
/// Trials are not revenue.</item>
/// <item>Trial conversion: trials that ended inside the window and are now paying / all trials that ended.</item>
/// <item>Churn: subscriptions cancelled inside the window / (paying now + cancelled inside the window).</item>
/// <item>Activation: dealers created between 7 days before the window and 7 days ago that loaded a car within
/// their first 7 days.</item>
/// <item>Cancellation reasons: surveys recorded in the window (revoked ones excluded), by outcome.</item>
/// </list>
/// </summary>
internal sealed class GetSaasMetricsQueryHandler(
    IApplicationDbContext context,
    IPlanCatalog planCatalog,
    IDateTimeProvider clock) : IQueryHandler<GetSaasMetricsQuery, SaasMetricsResponse>
{
    internal const int ActivationDays = 7;
    private const string DefaultCurrency = "USD";

    public async Task<Result<SaasMetricsResponse>> Handle(GetSaasMetricsQuery query, CancellationToken cancellationToken)
    {
        int window = Math.Clamp(query.WindowDays, 1, 365);
        DateTime to = clock.UtcNow;
        DateTime from = to.AddDays(-window);

        var subscriptions = await context.DealerSubscriptions
            .IgnoreQueryFilters()
            .Select(s => new { s.DealerId, s.Status, s.PlanCode, s.PlanId, s.StripeSubscriptionId, s.TrialEndsAt, s.CancelledAt })
            .ToListAsync(cancellationToken);

        bool IsPaying(SubscriptionStatus status, string? providerId) =>
            providerId is not null && (status == SubscriptionStatus.Active || status == SubscriptionStatus.PastDue);

        // MRR by plan.
        var plans = new Dictionary<string, PlanDetails?>(StringComparer.Ordinal);
        long mrr = 0;
        string? currency = null;
        var byPlan = new List<PlanMrr>();
        foreach (var group in subscriptions.Where(s => IsPaying(s.Status, s.StripeSubscriptionId)).GroupBy(s => s.PlanCode))
        {
            if (!plans.TryGetValue(group.Key, out PlanDetails? plan))
                plans[group.Key] = plan = await planCatalog.GetAsync(group.Key, cancellationToken);

            long planMrr = 0;
            if (plan is not null)
            {
                foreach (var sub in group)
                {
                    bool annual = plan.AnnualPriceId is not null && sub.PlanId == plan.AnnualPriceId && plan.AnnualAmountMinor is not null;
                    planMrr += annual ? plan.AnnualAmountMinor!.Value / 12 : plan.AmountMinor;
                }

                currency ??= plan.Currency;
            }

            mrr += planMrr;
            byPlan.Add(new PlanMrr(group.Key, group.Count(), planMrr));
        }

        int paying = subscriptions.Count(s => IsPaying(s.Status, s.StripeSubscriptionId));
        int trialing = subscriptions.Count(s => s.Status == SubscriptionStatus.Trialing);

        var endedTrials = subscriptions.Where(s => s.TrialEndsAt >= from && s.TrialEndsAt <= to).ToList();
        int converted = endedTrials.Count(s => IsPaying(s.Status, s.StripeSubscriptionId));

        int cancelled = subscriptions.Count(s => s.CancelledAt >= from && s.CancelledAt <= to);

        int signups = await context.DealerSettings.IgnoreQueryFilters()
            .CountAsync(d => d.CreatedAt >= from && d.CreatedAt <= to, cancellationToken);

        DateTime cohortFrom = from.AddDays(-ActivationDays);
        DateTime cohortTo = to.AddDays(-ActivationDays);
        var cohort = await context.DealerSettings.IgnoreQueryFilters()
            .Where(d => d.CreatedAt >= cohortFrom && d.CreatedAt <= cohortTo)
            .Select(d => new { d.DealerId, d.CreatedAt })
            .ToListAsync(cancellationToken);
        var cohortIds = cohort.Select(c => c.DealerId).ToList();
        var firstCars = await context.Cars.IgnoreQueryFilters()
            .Where(c => cohortIds.Contains(c.DealerId))
            .GroupBy(c => c.DealerId)
            .Select(g => new { DealerId = g.Key, First = g.Min(c => c.CreatedAt) })
            .ToDictionaryAsync(x => x.DealerId, x => x.First, cancellationToken);
        int activated = cohort.Count(d => firstCars.TryGetValue(d.DealerId, out DateTime first) && first <= d.CreatedAt.AddDays(ActivationDays));

        var reasons = await context.SubscriptionCancellations.IgnoreQueryFilters()
            .Where(c => c.RequestedAtUtc >= from && c.RequestedAtUtc <= to && c.RevokedAtUtc == null)
            .Select(c => new { c.Reason, c.Outcome })
            .ToListAsync(cancellationToken);
        var reasonCounts = reasons
            .GroupBy(r => r.Reason)
            .Select(g => new CancellationReasonCount(
                g.Key.ToString(),
                g.Count(r => r.Outcome == CancellationOutcome.Cancelled),
                g.Count(r => r.Outcome == CancellationOutcome.RetainedWithOffer)))
            .OrderByDescending(r => r.Cancelled + r.Retained)
            .ThenBy(r => r.Reason, StringComparer.Ordinal)
            .ToList();

        return new SaasMetricsResponse(
            window,
            from,
            to,
            mrr,
            currency ?? DefaultCurrency,
            byPlan.OrderByDescending(p => p.MrrMinor).ToList(),
            paying,
            trialing,
            signups,
            Rate(converted, endedTrials.Count),
            Rate(cancelled, paying + cancelled),
            Rate(activated, cohort.Count),
            reasonCounts);
    }

    private static RateMetric Rate(int numerator, int denominator) =>
        new(numerator, denominator, denominator == 0 ? null : Math.Round((decimal)numerator / denominator, 4));
}
