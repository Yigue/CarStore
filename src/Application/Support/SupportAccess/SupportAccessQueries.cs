using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Common;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Support.SupportAccess;

/// <summary>F6.2: the dealer's own grants, newest first (for Configuración).</summary>
public sealed record GetSupportAccessGrantsQuery : IQuery<IReadOnlyList<SupportAccessGrantDto>>;

internal sealed class GetSupportAccessGrantsQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant,
    IDateTimeProvider dateTimeProvider)
    : IQueryHandler<GetSupportAccessGrantsQuery, IReadOnlyList<SupportAccessGrantDto>>
{
    public async Task<Result<IReadOnlyList<SupportAccessGrantDto>>> Handle(
        GetSupportAccessGrantsQuery query,
        CancellationToken cancellationToken)
    {
        var guard = TenantGuard.EnsureHasTenant(tenant);
        if (guard.IsFailure)
        {
            return Result.Failure<IReadOnlyList<SupportAccessGrantDto>>(guard.Error);
        }

        DateTime now = dateTimeProvider.UtcNow;
        List<SupportAccessGrant> grants = await context.SupportAccessGrants
            .OrderByDescending(g => g.GrantedAtUtc)
            .Take(20)
            .ToListAsync(cancellationToken);

        return grants.Select(g => SupportAccessGrantMapper.ToDto(g, now)).ToList();
    }
}
