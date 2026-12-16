using SharedKernel;

namespace Domain.Users;

/// <summary>
/// saas-v2 F5.4: one issued session token. The JWT carries its id as the <c>session_id</c> claim and authentication
/// rejects a token whose session was revoked, which is what makes "close this session" and "sign out everywhere
/// else" possible with stateless tokens.
/// </summary>
public sealed class UserSession : Entity
{
    public const int UserAgentMaxLength = 512;
    public const int IpAddressMaxLength = 64;

    private UserSession()
    {
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime LastSeenAtUtc { get; private set; }
    public string? UserAgent { get; private set; }
    public string? IpAddress { get; private set; }

    /// <summary>SHA-256 hex of the user agent: how "a device we have seen before" is recognised.</summary>
    public string DeviceFingerprint { get; private set; } = string.Empty;

    public DateTime? RevokedAtUtc { get; private set; }

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && ExpiresAtUtc > nowUtc;

    public static UserSession Start(
        User user, string? userAgent, string? ipAddress, string deviceFingerprint, DateTime nowUtc, TimeSpan lifetime)
    {
        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            CreatedAtUtc = nowUtc,
            LastSeenAtUtc = nowUtc,
            ExpiresAtUtc = nowUtc.Add(lifetime),
            UserAgent = Truncate(userAgent, UserAgentMaxLength),
            IpAddress = Truncate(ipAddress, IpAddressMaxLength),
            DeviceFingerprint = deviceFingerprint,
        };

        // Platform admins have no dealer (Guid.Empty by ADR-1); the row is keyed by user, never tenant-filtered.
        if (user.DealerId != Guid.Empty)
            session.SetDealer(user.DealerId);
        return session;
    }

    public void Revoke(DateTime nowUtc) => RevokedAtUtc ??= nowUtc;

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
}
