using SharedKernel;

namespace Domain.Billing;

/// <summary>saas-v2 F4.3: why a dealer cancelled. Fixed codes so churn metrics can group them.</summary>
public enum CancellationReason
{
    TooExpensive,
    MissingFeatures,
    HardToUse,
    SwitchedProvider,
    ClosingBusiness,
    Temporary,
    Other,
}

/// <summary>saas-v2 F4.3: what came out of the cancellation flow.</summary>
public enum CancellationOutcome
{
    /// <summary>Cancellation scheduled at the end of the paid period.</summary>
    Cancelled,
    /// <summary>The dealer accepted the retention offer instead of cancelling.</summary>
    RetainedWithOffer,
}

/// <summary>
/// saas-v2 F4.3: one cancellation request with its mandatory reason (and the optional free-text
/// comment). Kept as billing history after a tenant purge, like <see cref="BillingRefundRecord"/>:
/// no foreign keys and no tenant query filter (platform metrics read across dealers).
/// </summary>
public sealed class SubscriptionCancellation : Entity
{
    public const int CommentMaxLength = 1000;

    private SubscriptionCancellation()
    {
    }

    public Guid SubscriptionId { get; private set; }
    public CancellationReason Reason { get; private set; }
    public CancellationOutcome Outcome { get; private set; }
    public string? Comment { get; private set; }
    public string PlanCode { get; private set; } = string.Empty;
    public Guid? RequestedByUserId { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    /// <summary>When the access actually ends (end of the paid period).</summary>
    public DateTime EffectiveAtUtc { get; private set; }
    /// <summary>Set when the dealer undoes a scheduled cancellation before it takes effect.</summary>
    public DateTime? RevokedAtUtc { get; private set; }

    public bool IsPending(DateTime nowUtc) =>
        Outcome == CancellationOutcome.Cancelled && RevokedAtUtc is null && EffectiveAtUtc > nowUtc;

    public void Revoke(DateTime nowUtc)
    {
        if (Outcome == CancellationOutcome.Cancelled && RevokedAtUtc is null)
        {
            RevokedAtUtc = nowUtc;
        }
    }

    public static SubscriptionCancellation Record(
        Guid dealerId,
        Guid subscriptionId,
        CancellationReason reason,
        CancellationOutcome outcome,
        string? comment,
        string planCode,
        Guid? requestedByUserId,
        DateTime requestedAtUtc,
        DateTime effectiveAtUtc)
    {
        string? trimmed = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (trimmed is { Length: > CommentMaxLength })
            throw new DomainException($"Cancellation comment cannot exceed {CommentMaxLength} characters.");

        var record = new SubscriptionCancellation
        {
            Id = Guid.NewGuid(),
            SubscriptionId = subscriptionId,
            Reason = reason,
            Outcome = outcome,
            Comment = trimmed,
            PlanCode = planCode,
            RequestedByUserId = requestedByUserId,
            RequestedAtUtc = requestedAtUtc,
            EffectiveAtUtc = effectiveAtUtc,
        };
        record.SetDealer(dealerId);
        return record;
    }
}
