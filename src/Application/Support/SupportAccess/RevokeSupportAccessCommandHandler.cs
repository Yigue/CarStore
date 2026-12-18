using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Common;
using Domain.Auditing;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Support.SupportAccess;

internal sealed class RevokeSupportAccessCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IUserContext userContext,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<RevokeSupportAccessCommand>
{
    public async Task<Result> Handle(RevokeSupportAccessCommand command, CancellationToken cancellationToken)
    {
        var guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return guard;
        }

        SupportAccessGrant? grant = await context.SupportAccessGrants
            .FirstOrDefaultAsync(g => g.Id == command.GrantId, cancellationToken);

        if (grant is null)
        {
            return Result.Failure(SupportAccessErrors.NotFound(command.GrantId));
        }

        // Revoking twice is a no-op, not an error: the dealer's intent is already satisfied.
        if (grant.RevokedAtUtc is not null)
        {
            return Result.Success();
        }

        DateTime now = dateTimeProvider.UtcNow;
        grant.Revoke(userContext.UserId, now);

        context.DealerAuditLogs.Add(DealerAuditLogEntry.Record(
            tenant.DealerId,
            nameof(SupportAccessGrant),
            grant.Id,
            "Revoke",
            oldValue: null,
            newValue: "revoked",
            actorUserId: userContext.UserId,
            reason: null,
            correlationId: Guid.NewGuid().ToString("N"),
            occurredAtUtc: now));

        await context.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
