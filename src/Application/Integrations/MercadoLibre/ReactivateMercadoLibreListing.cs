using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Tenancy;
using Domain.Cars.Attributes;
using Domain.Integrations;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Integrations.MercadoLibre;

/// <summary>
/// Auditoría B7: reactiva el aviso pausado de un auto con su precio actual. Antes, un cambio de precio pausaba el aviso
/// y no había forma de volver a publicarlo.
/// </summary>
public sealed record ReactivateMercadoLibreListingCommand(Guid CarId) : ICommand;

internal sealed class ReactivateMercadoLibreListingCommandHandler(
    IApplicationDbContext context,
    IMercadoLibreListingGateway gateway,
    ICurrentTenantService tenant,
    TimeProvider clock) : ICommandHandler<ReactivateMercadoLibreListingCommand>
{
    private const string Provider = "mercadolibre";

    public async Task<Result> Handle(ReactivateMercadoLibreListingCommand request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure(MercadoLibreListingErrors.NoTenant);
        }

        var car = await context.Cars.FirstOrDefaultAsync(c => c.Id == request.CarId, cancellationToken);
        if (car is null)
        {
            return Result.Failure(MercadoLibreListingErrors.CarNotFound);
        }

        if (car.ServiceCar is StatusServiceCar.Vendido or StatusServiceCar.Reservado or StatusServiceCar.Entregado)
        {
            return Result.Failure(MercadoLibreListingErrors.CarNotAvailable);
        }

        ExternalListing? listing = await context.ExternalListings.FirstOrDefaultAsync(l =>
            l.CarId == car.Id && l.Provider == Provider && l.Status == ExternalListingStatus.Paused, cancellationToken);
        if (listing is null)
        {
            return Result.Failure(MercadoLibreListingErrors.NoPausedListing);
        }

        if (car.Price.Currency != "ARS")
        {
            return Result.Failure(MercadoLibreListingErrors.CurrencyNotSupported);
        }

        // Primero el proveedor: si rechaza el cambio, el aviso sigue pausado y no miente en la ficha.
        Result updated = await gateway.UpdatePriceAsync(tenant.DealerId, listing.ExternalId, car.Price.Amount, cancellationToken);
        if (updated.IsFailure)
        {
            return updated;
        }

        listing.Reactivate(clock.GetUtcNow().UtcDateTime);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
