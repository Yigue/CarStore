using Application.Abstractions.Data;
using Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Application.Notifications;

/// <summary>
/// saas-v2 F4.2: the single write path for in-app notices. Idempotent per (dealer, dedupe key): producers run off the
/// outbox and webhook jobs, which redeliver, and a duplicate bell entry reads as a real second event.
/// Does not save: the caller owns the unit of work.
/// </summary>
internal sealed class NotificationPublisher(IApplicationDbContext context)
{
    public async Task<bool> PublishAsync(
        Guid dealerId,
        string kind,
        string title,
        string? body,
        string? linkPath,
        NotificationAudience audience,
        Guid? targetUserId,
        string dedupeKey,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        bool exists = await context.Notifications
            .IgnoreQueryFilters()
            .AnyAsync(n => n.DealerId == dealerId && n.DedupeKey == dedupeKey, cancellationToken);
        if (exists)
        {
            return false;
        }

        context.Notifications.Add(Notification.Create(dealerId, kind, title, body, linkPath, audience, targetUserId, dedupeKey, nowUtc));
        return true;
    }
}
