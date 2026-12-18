namespace Domain.Platform;

public enum PlatformAuditAction
{
    DealerSuspended,
    DealerReactivated,
    DealerProvisioned,
    SubscriptionRefunded,
    OwnerTransferred,
    /// <summary>F6.2: a super-admin opened a dealer while it had a live support-access grant.</summary>
    SupportAccessViewed,
}
