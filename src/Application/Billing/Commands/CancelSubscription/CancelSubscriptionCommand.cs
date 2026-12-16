using Application.Abstractions.Messaging;
using Domain.Billing;

namespace Application.Billing.Commands.CancelSubscription;

/// <summary>
/// saas-v2 F4.3: the authenticated dealer cancels (at period end) with a mandatory reason, or accepts
/// the retention offer instead (<paramref name="AcceptRetentionOffer"/>).
/// </summary>
public sealed record CancelSubscriptionCommand(
    CancellationReason Reason,
    string? Comment,
    bool AcceptRetentionOffer = false) : ICommand<CancelSubscriptionResponse>;

/// <param name="Outcome"><c>Cancelled</c> or <c>RetainedWithOffer</c>.</param>
/// <param name="EffectiveAtUtc">When access ends (only meaningful for <c>Cancelled</c>).</param>
public sealed record CancelSubscriptionResponse(CancellationOutcome Outcome, DateTime EffectiveAtUtc);

/// <summary>saas-v2 F4.3: undo a scheduled cancellation before it takes effect.</summary>
public sealed record ResumeSubscriptionCommand : ICommand;

/// <summary>saas-v2 F4.3: what the cancel dialog needs — the offer (if any) and a pending cancellation.</summary>
public sealed record GetCancellationStateQuery : IQuery<CancellationStateResponse>;

public sealed record CancellationStateResponse(
    string? RetentionOffer,
    DateTime? CancellationScheduledForUtc);
