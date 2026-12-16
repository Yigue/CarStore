using Domain.Users;

namespace Application.Abstractions.Authentication;

/// <summary>
/// saas-v2 F5.4: records each issued session (device, IP, dates) and answers whether a session id carried by a
/// token is still valid. Implemented in Infrastructure because it reads the HTTP request and caches lookups.
/// </summary>
public interface IUserSessionService
{
    /// <summary>
    /// Persists a new session for <paramref name="user"/> from the current request and returns its id (the
    /// token's <c>session_id</c>). Sends a "new device" security alert when the device was never seen for this user.
    /// </summary>
    Task<Guid> StartAsync(User user, CancellationToken cancellationToken);

    /// <summary>False once the session was revoked or expired. Cached briefly; revocations evict it.</summary>
    Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>Drops the cached answer so a revocation takes effect on the next request.</summary>
    void Evict(Guid sessionId);
}
