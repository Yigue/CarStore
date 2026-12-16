using Application.Abstractions.Authentication;
using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Billing.Commands.CancelSubscription;

internal static class CancellationErrors
{
    public static readonly Error NoLiveSubscription = Error.Conflict(
        "Subscription.NoLiveSubscription",
        "No hay una suscripción activa para cancelar.");

    public static readonly Error AlreadyScheduled = Error.Conflict(
        "Subscription.CancellationAlreadyScheduled",
        "La cancelación ya está programada para el fin del período.");

    public static readonly Error OfferUnavailable = Error.Conflict(
        "Subscription.RetentionOfferUnavailable",
        "La oferta ya no está disponible para tu cuenta.");

    public static readonly Error NothingToResume = Error.Conflict(
        "Subscription.NothingToResume",
        "No hay una cancelación programada para deshacer.");
}

/// <summary>
/// saas-v2 F4.3. Policy:
/// <list type="bullet">
/// <item>Cancellation is always at period end — the dealer keeps what they paid for.</item>
/// <item>The retention offer is shown once per dealer: after accepting it, it is not offered again.</item>
/// <item>Every request is recorded with its reason, including the ones saved by the offer, for churn metrics.</item>
/// </list>
/// </summary>
internal sealed class CancelSubscriptionCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenantService,
    IUserContext userContext,
    ISubscriptionGateway gateway,
    IRetentionOfferProvider retentionOffers,
    IDateTimeProvider clock) : ICommandHandler<CancelSubscriptionCommand, CancelSubscriptionResponse>
{
    public async Task<Result<CancelSubscriptionResponse>> Handle(CancelSubscriptionCommand command, CancellationToken cancellationToken)
    {
        if (!tenantService.HasTenant)
            return Result.Failure<CancelSubscriptionResponse>(CancellationErrors.NoLiveSubscription);

        Guid dealerId = tenantService.DealerId;
        DateTime now = clock.UtcNow;

        DealerSubscription? subscription = await context.DealerSubscriptions
            .FirstOrDefaultAsync(s => s.DealerId == dealerId, cancellationToken);
        if (subscription is null ||
            string.IsNullOrWhiteSpace(subscription.StripeSubscriptionId) ||
            subscription.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Trialing or SubscriptionStatus.PastDue))
        {
            return Result.Failure<CancelSubscriptionResponse>(CancellationErrors.NoLiveSubscription);
        }

        List<SubscriptionCancellation> history = await context.SubscriptionCancellations
            .Where(c => c.DealerId == dealerId)
            .ToListAsync(cancellationToken);

        if (history.Any(c => c.IsPending(now)))
            return Result.Failure<CancelSubscriptionResponse>(CancellationErrors.AlreadyScheduled);

        Guid? userId = userContext.UserId == Guid.Empty ? null : userContext.UserId;

        if (command.AcceptRetentionOffer)
        {
            RetentionOffer? offer = RetentionOfferPolicy.For(retentionOffers, history);
            if (offer is null)
                return Result.Failure<CancelSubscriptionResponse>(CancellationErrors.OfferUnavailable);

            await gateway.ApplyCouponAsync(subscription.StripeSubscriptionId, offer.CouponId, cancellationToken);
            context.SubscriptionCancellations.Add(SubscriptionCancellation.Record(
                dealerId, subscription.Id, command.Reason, CancellationOutcome.RetainedWithOffer, command.Comment,
                subscription.PlanCode, userId, now, subscription.CurrentPeriodEnd));
            await context.SaveChangesAsync(cancellationToken);
            return new CancelSubscriptionResponse(CancellationOutcome.RetainedWithOffer, subscription.CurrentPeriodEnd);
        }

        // A trial has no paid period: it ends when the trial does.
        DateTime effectiveAt = subscription.Status == SubscriptionStatus.Trialing && subscription.TrialEndsAt is { } trialEnd
            ? trialEnd
            : subscription.CurrentPeriodEnd;

        await gateway.CancelSubscriptionAsync(subscription.StripeSubscriptionId, cancellationToken);
        context.SubscriptionCancellations.Add(SubscriptionCancellation.Record(
            dealerId, subscription.Id, command.Reason, CancellationOutcome.Cancelled, command.Comment,
            subscription.PlanCode, userId, now, effectiveAt));
        await context.SaveChangesAsync(cancellationToken);

        return new CancelSubscriptionResponse(CancellationOutcome.Cancelled, effectiveAt);
    }
}

internal static class RetentionOfferPolicy
{
    /// <summary>The configured offer, unless this dealer already accepted one.</summary>
    public static RetentionOffer? For(IRetentionOfferProvider provider, IEnumerable<SubscriptionCancellation> history) =>
        history.Any(c => c.Outcome == CancellationOutcome.RetainedWithOffer) ? null : provider.Current;
}

internal sealed class ResumeSubscriptionCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenantService,
    ISubscriptionGateway gateway,
    IDateTimeProvider clock) : ICommandHandler<ResumeSubscriptionCommand>
{
    public async Task<Result> Handle(ResumeSubscriptionCommand command, CancellationToken cancellationToken)
    {
        if (!tenantService.HasTenant)
            return Result.Failure(CancellationErrors.NothingToResume);

        Guid dealerId = tenantService.DealerId;
        DateTime now = clock.UtcNow;

        List<SubscriptionCancellation> pending = (await context.SubscriptionCancellations
                .Where(c => c.DealerId == dealerId && c.Outcome == CancellationOutcome.Cancelled && c.RevokedAtUtc == null)
                .ToListAsync(cancellationToken))
            .Where(c => c.IsPending(now))
            .ToList();
        if (pending.Count == 0)
            return Result.Failure(CancellationErrors.NothingToResume);

        DealerSubscription? subscription = await context.DealerSubscriptions
            .FirstOrDefaultAsync(s => s.DealerId == dealerId, cancellationToken);
        if (subscription is null || string.IsNullOrWhiteSpace(subscription.StripeSubscriptionId))
            return Result.Failure(CancellationErrors.NothingToResume);

        await gateway.ResumeSubscriptionAsync(subscription.StripeSubscriptionId, cancellationToken);
        foreach (SubscriptionCancellation cancellation in pending)
            cancellation.Revoke(now);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

internal sealed class GetCancellationStateQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenantService,
    IRetentionOfferProvider retentionOffers,
    IDateTimeProvider clock) : IQueryHandler<GetCancellationStateQuery, CancellationStateResponse>
{
    public async Task<Result<CancellationStateResponse>> Handle(GetCancellationStateQuery query, CancellationToken cancellationToken)
    {
        if (!tenantService.HasTenant)
            return new CancellationStateResponse(null, null);

        DateTime now = clock.UtcNow;
        List<SubscriptionCancellation> history = await context.SubscriptionCancellations
            .AsNoTracking()
            .Where(c => c.DealerId == tenantService.DealerId)
            .ToListAsync(cancellationToken);

        DateTime? scheduled = history.Where(c => c.IsPending(now)).Select(c => (DateTime?)c.EffectiveAtUtc).Max();
        return new CancellationStateResponse(RetentionOfferPolicy.For(retentionOffers, history)?.Description, scheduled);
    }
}
