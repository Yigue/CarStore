using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.Sessions;

public static class SessionErrors
{
    public static readonly Error NotFound = Error.NotFound("Users.SessionNotFound", "La sesión no existe o ya fue cerrada.");
}

public sealed record UserSessionDto(
    Guid Id,
    string Device,
    string? IpAddress,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    bool IsCurrent);

/// <summary>saas-v2 F5.4: the caller's open sessions, newest first.</summary>
public sealed record GetMySessionsQuery : IQuery<IReadOnlyList<UserSessionDto>>;

internal sealed class GetMySessionsQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IDateTimeProvider clock) : IQueryHandler<GetMySessionsQuery, IReadOnlyList<UserSessionDto>>
{
    public async Task<Result<IReadOnlyList<UserSessionDto>>> Handle(GetMySessionsQuery query, CancellationToken cancellationToken)
    {
        Guid userId = userContext.UserId;
        Guid? current = userContext.SessionId;
        DateTime now = clock.UtcNow;

        var rows = await context.UserSessions
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedAtUtc == null && s.ExpiresAtUtc > now)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Select(s => new { s.Id, s.UserAgent, s.IpAddress, s.CreatedAtUtc, s.ExpiresAtUtc })
            .ToListAsync(cancellationToken);

        return rows
            .Select(s => new UserSessionDto(
                s.Id, DeviceLabels.Describe(s.UserAgent), s.IpAddress, s.CreatedAtUtc, s.ExpiresAtUtc, s.Id == current))
            .ToList();
    }
}

/// <summary>saas-v2 F5.4: closes one of the caller's sessions (its token stops working right away).</summary>
public sealed record RevokeMySessionCommand(Guid SessionId) : ICommand;

internal sealed class RevokeMySessionCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IDateTimeProvider clock,
    IUserSessionService? sessions = null) : ICommandHandler<RevokeMySessionCommand>
{
    public async Task<Result> Handle(RevokeMySessionCommand command, CancellationToken cancellationToken)
    {
        UserSession? session = await context.UserSessions
            .SingleOrDefaultAsync(s => s.Id == command.SessionId && s.UserId == userContext.UserId, cancellationToken);
        if (session is null || !session.IsActive(clock.UtcNow))
            return Result.Failure(SessionErrors.NotFound);

        session.Revoke(clock.UtcNow);
        await context.SaveChangesAsync(cancellationToken);
        sessions?.Evict(session.Id);
        return Result.Success();
    }
}

/// <summary>saas-v2 F5.4: "cerrar sesión en todos los demás dispositivos". Returns how many were closed.</summary>
public sealed record RevokeOtherSessionsCommand : ICommand<int>;

internal sealed class RevokeOtherSessionsCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IDateTimeProvider clock,
    IUserSessionService? sessions = null) : ICommandHandler<RevokeOtherSessionsCommand, int>
{
    public async Task<Result<int>> Handle(RevokeOtherSessionsCommand command, CancellationToken cancellationToken) =>
        await UserSessionRevocation.RevokeOthersAsync(
            context, userContext.UserId, userContext.SessionId, clock.UtcNow, sessions, cancellationToken);
}

public static class UserSessionRevocation
{
    /// <summary>Revokes every open session of <paramref name="userId"/> except <paramref name="keep"/>.</summary>
    public static async Task<int> RevokeOthersAsync(
        IApplicationDbContext context,
        Guid userId,
        Guid? keep,
        DateTime nowUtc,
        IUserSessionService? sessions,
        CancellationToken cancellationToken)
    {
        List<UserSession> open = await context.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAtUtc == null && s.ExpiresAtUtc > nowUtc && s.Id != keep)
            .ToListAsync(cancellationToken);

        foreach (UserSession session in open)
            session.Revoke(nowUtc);

        await context.SaveChangesAsync(cancellationToken);

        foreach (UserSession session in open)
            sessions?.Evict(session.Id);

        return open.Count;
    }
}
