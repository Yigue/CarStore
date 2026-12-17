using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Common;
using Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Notifications;

public sealed record NotificationDto(
    Guid Id,
    string Kind,
    string Title,
    string? Body,
    string? LinkPath,
    DateTime CreatedAtUtc,
    bool IsRead);

public sealed record NotificationListResponse(int UnreadCount, IReadOnlyList<NotificationDto> Items);

internal static class NotificationScope
{
    /// <summary>What the caller may see: everyone's notices, admin notices only for admins, their own.</summary>
    public static IQueryable<Notification> VisibleTo(IQueryable<Notification> source, Guid userId, bool isAdmin) =>
        source.Where(n =>
            n.Audience == NotificationAudience.Everyone
            || (n.Audience == NotificationAudience.Admins && isAdmin)
            || (n.Audience == NotificationAudience.User && n.TargetUserId == userId));
}

/// <summary>saas-v2 F4.2: the bell. Newest first; the unread count covers every visible notice, not just the page.</summary>
public sealed record ListMyNotificationsQuery(int Limit = 20) : IQuery<NotificationListResponse>;

internal sealed class ListMyNotificationsQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IUserContext user) : IQueryHandler<ListMyNotificationsQuery, NotificationListResponse>
{
    public async Task<Result<NotificationListResponse>> Handle(ListMyNotificationsQuery query, CancellationToken cancellationToken)
    {
        Result guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return Result.Failure<NotificationListResponse>(guard.Error);
        }

        int limit = Math.Clamp(query.Limit, 1, 50);
        Guid userId = user.UserId;
        IQueryable<Notification> visible = NotificationScope.VisibleTo(context.Notifications.AsNoTracking(), userId, user.IsAdmin);
        IQueryable<Guid> readIds = context.NotificationReads.Where(r => r.UserId == userId).Select(r => r.NotificationId);

        int unread = await visible.CountAsync(n => !readIds.Contains(n.Id), cancellationToken);

        List<NotificationDto> items = (await visible
                .OrderByDescending(n => n.CreatedAtUtc)
                .Take(limit)
                .Select(n => new { n.Id, n.Kind, n.Title, n.Body, n.LinkPath, n.CreatedAtUtc, IsRead = readIds.Contains(n.Id) })
                .ToListAsync(cancellationToken))
            .Select(n => new NotificationDto(n.Id, n.Kind, n.Title, n.Body, n.LinkPath, n.CreatedAtUtc, n.IsRead))
            .ToList();

        return new NotificationListResponse(unread, items);
    }
}

/// <summary>Marks one notification read. Idempotent; a notice the caller cannot see answers NotFound.</summary>
public sealed record MarkNotificationReadCommand(Guid NotificationId) : ICommand;

internal sealed class MarkNotificationReadCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IUserContext user,
    IDateTimeProvider clock) : ICommandHandler<MarkNotificationReadCommand>
{
    public async Task<Result> Handle(MarkNotificationReadCommand command, CancellationToken cancellationToken)
    {
        Result guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return guard;
        }

        bool visible = await NotificationScope.VisibleTo(context.Notifications.AsNoTracking(), user.UserId, user.IsAdmin)
            .AnyAsync(n => n.Id == command.NotificationId, cancellationToken);
        if (!visible)
        {
            return Result.Failure(Error.NotFound("Notification.NotFound", "La notificación no existe."));
        }

        bool already = await context.NotificationReads
            .AnyAsync(r => r.NotificationId == command.NotificationId && r.UserId == user.UserId, cancellationToken);
        if (!already)
        {
            context.NotificationReads.Add(new NotificationRead(command.NotificationId, user.UserId, clock.UtcNow));
            await context.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }
}

/// <summary>Marks every visible, still unread notification read.</summary>
public sealed record MarkAllNotificationsReadCommand : ICommand<int>;

internal sealed class MarkAllNotificationsReadCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IUserContext user,
    IDateTimeProvider clock) : ICommandHandler<MarkAllNotificationsReadCommand, int>
{
    public async Task<Result<int>> Handle(MarkAllNotificationsReadCommand command, CancellationToken cancellationToken)
    {
        Result guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return Result.Failure<int>(guard.Error);
        }

        Guid userId = user.UserId;
        IQueryable<Guid> readIds = context.NotificationReads.Where(r => r.UserId == userId).Select(r => r.NotificationId);
        List<Guid> unread = await NotificationScope.VisibleTo(context.Notifications.AsNoTracking(), userId, user.IsAdmin)
            .Where(n => !readIds.Contains(n.Id))
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);

        DateTime now = clock.UtcNow;
        foreach (Guid id in unread)
        {
            context.NotificationReads.Add(new NotificationRead(id, userId, now));
        }

        if (unread.Count > 0)
        {
            await context.SaveChangesAsync(cancellationToken);
        }

        return unread.Count;
    }
}
