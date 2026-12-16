using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Email;
using Application.Users;
using Application.Users.Sessions;
using Domain.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SharedKernel;

namespace Infrastructure.Authentication;

/// <summary>saas-v2 F5.4: see <see cref="IUserSessionService"/>.</summary>
internal sealed class UserSessionService(
    IApplicationDbContext context,
    IHttpContextAccessor httpContextAccessor,
    IMemoryCache cache,
    IConfiguration configuration,
    IDateTimeProvider clock,
    IBackgroundEmailQueue? emailQueue = null) : IUserSessionService
{
    /// <summary>How long an "is this session still valid" answer is reused. A revocation evicts it at once on
    /// this instance; other instances notice within this window.</summary>
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    public async Task<Guid> StartAsync(User user, CancellationToken cancellationToken)
    {
        HttpContext? http = httpContextAccessor.HttpContext;
        string? userAgent = http?.Request.Headers.UserAgent.ToString();
        string? ip = http?.Connection.RemoteIpAddress?.ToString();
        string fingerprint = DeviceLabels.Fingerprint(userAgent);
        DateTime now = clock.UtcNow;

        bool hadSessions = await context.UserSessions.AnyAsync(s => s.UserId == user.Id, cancellationToken);
        bool knownDevice = hadSessions && await context.UserSessions
            .AnyAsync(s => s.UserId == user.Id && s.DeviceFingerprint == fingerprint, cancellationToken);

        int minutes = configuration.GetValue<int>("Jwt:ExpirationInMinutes");
        var session = UserSession.Start(
            user, userAgent, ip, fingerprint, now, TimeSpan.FromMinutes(minutes > 0 ? minutes : 60));
        context.UserSessions.Add(session);
        await context.SaveChangesAsync(cancellationToken);

        if (hadSessions && !knownDevice)
        {
            SecurityAlerts.Notify(
                emailQueue, user, SecurityAlerts.NewDeviceSignIn(DeviceLabels.Describe(userAgent), ip), now);
        }

        return session.Id;
    }

    public async Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey(sessionId), out bool cached))
            return cached;

        DateTime now = clock.UtcNow;
        bool active = await context.UserSessions
            .AsNoTracking()
            .AnyAsync(s => s.Id == sessionId && s.RevokedAtUtc == null && s.ExpiresAtUtc > now, cancellationToken);

        cache.Set(CacheKey(sessionId), active, CacheFor);
        return active;
    }

    public void Evict(Guid sessionId) => cache.Remove(CacheKey(sessionId));

    private static string CacheKey(Guid sessionId) => $"user-session:{sessionId:N}";
}
