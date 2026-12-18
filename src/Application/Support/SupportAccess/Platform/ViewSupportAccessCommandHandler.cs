using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Platform.AuditLogs;
using Domain.Platform;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Support.SupportAccess.Platform;

internal sealed class ViewSupportAccessCommandHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IDateTimeProvider dateTimeProvider)
    : ICommandHandler<ViewSupportAccessCommand, SupportAccessGrantDto?>
{
    public async Task<Result<SupportAccessGrantDto?>> Handle(ViewSupportAccessCommand command, CancellationToken cancellationToken)
    {
        DateTime now = dateTimeProvider.UtcNow;

        SupportAccessGrant? grant = await context.SupportAccessGrants
            .Where(g => g.DealerId == command.DealerId && g.RevokedAtUtc == null && g.ExpiresAtUtc > now)
            .OrderByDescending(g => g.GrantedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (grant is null)
        {
            return Result.Success<SupportAccessGrantDto?>(null);
        }

        // The audit recorder keys on the DealerSettings row, which has its own id (not the dealer id).
        Guid? dealerSettingsId = await context.DealerSettings
            .Where(d => d.DealerId == command.DealerId)
            .Select(d => (Guid?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (dealerSettingsId is not null)
        {
            var recorder = new PlatformAuditLogRecorder(context);
            await recorder.RecordAsync(
                dealerSettingsId: dealerSettingsId.Value,
                action: PlatformAuditAction.SupportAccessViewed,
                actorUserId: userContext.UserId,
                actorKind: PlatformAuditActorKind.SuperAdmin,
                occurredAtUtc: now,
                sourceEventKey: $"support-access-viewed:{grant.Id:N}:{userContext.UserId:N}",
                reason: grant.Reason,
                cancellationToken: cancellationToken);
        }

        await context.SaveChangesAsync(cancellationToken);

        return SupportAccessGrantMapper.ToDto(grant, now);
    }
}
