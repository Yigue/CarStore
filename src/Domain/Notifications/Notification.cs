using SharedKernel;

namespace Domain.Notifications;

/// <summary>Who sees a notification inside its dealer.</summary>
public enum NotificationAudience
{
    /// <summary>Every user of the dealer.</summary>
    Everyone = 0,

    /// <summary>Dealer administrators only (billing, account health).</summary>
    Admins = 1,

    /// <summary>One user (<see cref="Notification.TargetUserId"/>).</summary>
    User = 2,
}

/// <summary>
/// saas-v2 F4.2: an in-app notice for the bell in the panel. One row per event, not per recipient; each user's read
/// state lives in <see cref="NotificationRead"/>. <see cref="DedupeKey"/> makes publishing idempotent, which matters
/// because every producer runs off the outbox or a webhook job and both redeliver.
/// </summary>
public sealed class Notification : Entity
{
    public const int MaxTitleLength = 160;
    public const int MaxBodyLength = 400;
    public const int MaxKeyLength = 200;

    public string Kind { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string? Body { get; private set; }
    /// <summary>Relative panel route the notice leads to, e.g. <c>/dashboard/leads</c>.</summary>
    public string? LinkPath { get; private set; }
    public NotificationAudience Audience { get; private set; }
    public Guid? TargetUserId { get; private set; }
    public string DedupeKey { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    private Notification() { }

    public static Notification Create(
        Guid dealerId,
        string kind,
        string title,
        string? body,
        string? linkPath,
        NotificationAudience audience,
        Guid? targetUserId,
        string dedupeKey,
        DateTime createdAtUtc)
    {
        if (audience == NotificationAudience.User && targetUserId is null)
            throw new DomainException("A user-targeted notification needs a target user.");
        if (string.IsNullOrWhiteSpace(dedupeKey))
            throw new DomainException("A notification needs a dedupe key.");

        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Title = Truncate(title, MaxTitleLength)!,
            Body = Truncate(body, MaxBodyLength),
            LinkPath = linkPath,
            Audience = audience,
            TargetUserId = audience == NotificationAudience.User ? targetUserId : null,
            DedupeKey = Truncate(dedupeKey, MaxKeyLength)!,
            CreatedAtUtc = createdAtUtc,
        };
        notification.SetDealer(dealerId);
        return notification;
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}

/// <summary>A user has read a notification.</summary>
public sealed class NotificationRead
{
    public Guid NotificationId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime ReadAtUtc { get; private set; }

    private NotificationRead() { }

    public NotificationRead(Guid notificationId, Guid userId, DateTime readAtUtc)
    {
        NotificationId = notificationId;
        UserId = userId;
        ReadAtUtc = readAtUtc;
    }
}

public static class NotificationKinds
{
    public const string NewLead = "lead.new";
    public const string LeadAssigned = "lead.assigned";
    public const string PaymentFailed = "billing.payment_failed";
    public const string TrialEnding = "billing.trial_ending";
    public const string TrialActivation = "trial.activation";
}
