using Application.Abstractions.Authentication;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Application.Users.Login;
using Domain.Users;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Users.SwitchDealer;

/// <summary>
/// sfc B6.3 / RN-043: the dealers the caller can switch to (home dealer + membership grants), so the panel can offer
/// a dealer switcher instead of forcing a sign-out. Lives next to SwitchDealer because it resolves memberships across
/// dealers the same way (and is allow-listed for it).
/// </summary>
public sealed record GetMyDealersQuery : IQuery<MyDealersResponse>;

public sealed record MyDealersResponse(Guid? CurrentDealerId, IReadOnlyList<AvailableDealer> Dealers);

internal sealed class GetMyDealersQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    ICurrentTenantService tenant) : IQueryHandler<GetMyDealersQuery, MyDealersResponse>
{
    public async Task<Result<MyDealersResponse>> Handle(GetMyDealersQuery query, CancellationToken cancellationToken)
    {
        User? user = await context.Users
            .AsNoTracking()
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(u => u.Id == userContext.UserId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<MyDealersResponse>(UserErrors.InvalidCredentials);
        }

        Dictionary<Guid, Guid> memberships =
            await DealerAccessResolver.GetEffectiveMembershipsAsync(context, user, cancellationToken);
        List<Guid> dealerIds = memberships.Keys.ToList();

        List<AvailableDealer> dealers = (await context.DealerSettings
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(d => dealerIds.Contains(d.DealerId))
                .Select(d => new { d.DealerId, d.DealerName })
                .ToListAsync(cancellationToken))
            .Select(d => new AvailableDealer(d.DealerId, d.DealerName))
            .OrderBy(d => d.DealerName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Guid? current = tenant.HasTenant && tenant.DealerId != Guid.Empty ? tenant.DealerId : null;
        return new MyDealersResponse(current, dealers);
    }
}
