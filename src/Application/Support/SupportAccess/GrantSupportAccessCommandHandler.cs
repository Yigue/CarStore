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

internal sealed class GrantSupportAccessCommandHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IUserContext userContext,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<GrantSupportAccessCommand, SupportAccessGrantDto>
{
    /// <summary>Who the grant is for, shown to the dealer and recorded in the audit trail.</summary>
    public const string SupportIdentifier = "CarStore soporte";

    public async Task<Result<SupportAccessGrantDto>> Handle(GrantSupportAccessCommand command, CancellationToken cancellationToken)
    {
        var guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return Result.Failure<SupportAccessGrantDto>(guard.Error);
        }

        DateTime now = dateTimeProvider.UtcNow;

        // One live grant at a time: a second grant would silently extend what the dealer consented to.
        bool hasActive = await context.SupportAccessGrants
            .AnyAsync(g => g.RevokedAtUtc == null && g.ExpiresAtUtc > now, cancellationToken);

        if (hasActive)
        {
            return Result.Failure<SupportAccessGrantDto>(SupportAccessErrors.AlreadyActive);
        }

        SupportAccessGrant grant;
        try
        {
            grant = SupportAccessGrant.Grant(
                tenant.DealerId,
                userContext.UserId,
                SupportIdentifier,
                command.DurationHours,
                command.Reason,
                now);
        }
        catch (DomainException ex)
        {
            return Result.Failure<SupportAccessGrantDto>(Error.Validation("SupportAccess.Invalid", ex.Message));
        }

        context.SupportAccessGrants.Add(grant);
        context.DealerAuditLogs.Add(DealerAuditLogEntry.Record(
            tenant.DealerId,
            nameof(SupportAccessGrant),
            grant.Id,
            "Grant",
            oldValue: null,
            newValue: $"{command.DurationHours}h",
            actorUserId: userContext.UserId,
            reason: grant.Reason,
            correlationId: Guid.NewGuid().ToString("N"),
            occurredAtUtc: now));

        await context.SaveChangesAsync(cancellationToken);

        return SupportAccessGrantMapper.ToDto(grant, now);
    }
}
