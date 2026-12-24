using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Storage;
using Application.Abstractions.Tenancy;
using Domain.Cars.Attributes;
using Domain.Integrations;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Integrations.MercadoLibre;

/// <summary>What MercadoLibre needs to create the item. Category and listing type are deployment config (see the gateway).</summary>
public sealed record MercadoLibreItemDraft(
    string Title,
    decimal Price,
    string CurrencyId,
    IReadOnlyList<string> PictureUrls,
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>Creates the item on MercadoLibre with the dealer's connection. Implemented in Infrastructure.</summary>
public interface IMercadoLibreListingGateway
{
    Task<Result<string>> CreateItemAsync(Guid dealerId, MercadoLibreItemDraft draft, CancellationToken cancellationToken);

    /// <summary>Changes the price of an existing item (used when a paused listing is reactivated).</summary>
    Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken cancellationToken);
}

public static class MercadoLibreListingErrors
{
    public static readonly Error NoTenant = Error.Forbidden("MercadoLibre.NoTenant", "No hay un concesionario activo en la sesión.");
    public static readonly Error CarNotFound = Error.NotFound("MercadoLibre.CarNotFound", "No encontramos ese auto.");
    public static readonly Error AlreadyPublished = Error.Conflict("MercadoLibre.AlreadyPublished", "Este auto ya está publicado en MercadoLibre.");
    public static readonly Error NoPhotos = Error.Validation("MercadoLibre.NoPhotos", "Subí al menos una foto del auto antes de publicarlo.");
    public static readonly Error PhotoNotPublic = Error.Validation("MercadoLibre.PhotoNotPublic", "Las fotos del auto deben tener una URL pública para publicarse.");
    public static readonly Error NoPausedListing = Error.NotFound("MercadoLibre.NoPausedListing", "Este auto no tiene una publicación pausada para reactivar.");
    public static readonly Error CarNotAvailable = Error.Conflict("MercadoLibre.CarNotAvailable", "Un auto vendido, reservado o entregado no se puede publicar.");
    public static readonly Error CurrencyNotSupported = Error.Validation("MercadoLibre.CurrencyNotSupported", "MercadoLibre publica en pesos: cambiá el precio a ARS.");
}

/// <summary>saas-v2 F3.6: publishes a car in the dealer's MercadoLibre account and records the item as an ExternalListing.</summary>
public sealed record PublishCarToMercadoLibreCommand(Guid CarId) : ICommand<string>;

internal sealed class PublishCarToMercadoLibreCommandHandler(
    IApplicationDbContext context,
    IMercadoLibreListingGateway gateway,
    ICurrentTenantService tenant,
    IStorageService storage,
    TimeProvider clock) : ICommandHandler<PublishCarToMercadoLibreCommand, string>
{
    private const string Provider = "mercadolibre";

    /// <summary>MercadoLibre descarga las fotos al crear el aviso; el enlace firmado solo debe vivir hasta entonces.</summary>
    private static readonly TimeSpan PictureUrlTtl = TimeSpan.FromMinutes(30);

    public async Task<Result<string>> Handle(PublishCarToMercadoLibreCommand request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure<string>(MercadoLibreListingErrors.NoTenant);
        }

        var car = await context.Cars
            .Include(c => c.Marca)
            .Include(c => c.Modelo)
            .Include(c => c.Images)
            .FirstOrDefaultAsync(c => c.Id == request.CarId, cancellationToken);
        if (car is null)
        {
            return Result.Failure<string>(MercadoLibreListingErrors.CarNotFound);
        }

        // Auditoría B6: un auto ya vendido, reservado o entregado no puede aparecer a la venta.
        if (car.ServiceCar is StatusServiceCar.Vendido or StatusServiceCar.Reservado or StatusServiceCar.Entregado)
        {
            return Result.Failure<string>(MercadoLibreListingErrors.CarNotAvailable);
        }

        bool alreadyPublished = await context.ExternalListings.AnyAsync(l =>
            l.CarId == car.Id && l.Provider == Provider && l.Status != ExternalListingStatus.Closed, cancellationToken);
        if (alreadyPublished)
        {
            return Result.Failure<string>(MercadoLibreListingErrors.AlreadyPublished);
        }

        if (car.Price.Currency != "ARS")
        {
            return Result.Failure<string>(MercadoLibreListingErrors.CurrencyNotSupported);
        }

        // Auditoría B2: las fotos subidas solo tienen ObjectKey; se les da un enlace temporal legible por MercadoLibre.
        var photos = new List<string>();
        foreach (var image in car.Images.OrderBy(i => i.DisplayOrder))
        {
            if (!string.IsNullOrWhiteSpace(image.ImageUrl))
            {
                photos.Add(image.ImageUrl);
            }
            else if (!string.IsNullOrWhiteSpace(image.ObjectKey))
            {
                Uri url = await storage.GetPresignedUrlAsync(image.ObjectKey, PictureUrlTtl, cancellationToken);
                photos.Add(url.ToString());
            }
        }

        if (photos.Count == 0)
        {
            return Result.Failure<string>(MercadoLibreListingErrors.NoPhotos);
        }

        if (photos.Any(p => !Uri.TryCreate(p, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            return Result.Failure<string>(MercadoLibreListingErrors.PhotoNotPublic);
        }

        var draft = new MercadoLibreItemDraft(
            Title: $"{car.Marca.Nombre} {car.Modelo.Nombre} {car.Anio}",
            Price: car.Price.Amount,
            CurrencyId: "ARS",
            PictureUrls: photos,
            Attributes: new Dictionary<string, string>
            {
                ["BRAND"] = car.Marca.Nombre,
                ["MODEL"] = car.Modelo.Nombre,
                ["VEHICLE_YEAR"] = car.Anio.ToString(),
                ["KILOMETERS"] = $"{car.Kilometraje} km",
            });

        // Auditoría B3: se reserva la fila antes de llamar a MercadoLibre. Si dos pedidos llegan a la vez,
        // el índice único (dealer, proveedor, auto) o el estado "publishing" hace que el segundo falle sin publicar.
        DateTime now = clock.GetUtcNow().UtcDateTime;
        ExternalListing? previous = await context.ExternalListings.FirstOrDefaultAsync(l =>
            l.CarId == car.Id && l.Provider == Provider, cancellationToken);
        ExternalListing reservation;
        bool isNewReservation = previous is null;
        if (previous is null)
        {
            reservation = ExternalListing.Reserve(tenant.DealerId, car.Id, Provider, now);
            context.ExternalListings.Add(reservation);
        }
        else if (previous.Status == ExternalListingStatus.Closed)
        {
            previous.MarkPublishing(now);
            reservation = previous;
        }
        else
        {
            return Result.Failure<string>(MercadoLibreListingErrors.AlreadyPublished);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DbUpdateException)
        {
            // Perdió la carrera contra otro pedido que reservó el mismo auto.
            return Result.Failure<string>(MercadoLibreListingErrors.AlreadyPublished);
        }

        Result<string> created = await gateway.CreateItemAsync(tenant.DealerId, draft, cancellationToken);
        if (created.IsFailure)
        {
            // Un alta que el proveedor rechazó no deja aviso: se borra la reserva. Una republicación vuelve a cerrada.
            if (isNewReservation)
            {
                context.ExternalListings.Remove(reservation);
            }
            else
            {
                reservation.MarkClosed(clock.GetUtcNow().UtcDateTime);
                reservation.MarkSyncError(created.Error.Description, clock.GetUtcNow().UtcDateTime);
            }

            await context.SaveChangesAsync(cancellationToken);
            return Result.Failure<string>(created.Error);
        }

        reservation.Relist(created.Value, clock.GetUtcNow().UtcDateTime);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success(created.Value);
    }
}

/// <summary>saas-v2 F3.6: the car's publications and their status, for the car sheet.</summary>
public sealed record CarExternalListingDto(string Provider, string ExternalId, string Status, string? LastError, DateTime LastSyncedAtUtc);

public sealed record ListCarExternalListingsQuery(Guid CarId) : IQuery<IReadOnlyList<CarExternalListingDto>>;

internal sealed class ListCarExternalListingsQueryHandler(
    IApplicationDbContext context,
    ICurrentTenantService tenant) : IQueryHandler<ListCarExternalListingsQuery, IReadOnlyList<CarExternalListingDto>>
{
    public async Task<Result<IReadOnlyList<CarExternalListingDto>>> Handle(ListCarExternalListingsQuery request, CancellationToken cancellationToken)
    {
        if (!tenant.HasTenant)
        {
            return Result.Failure<IReadOnlyList<CarExternalListingDto>>(MercadoLibreListingErrors.NoTenant);
        }

        List<CarExternalListingDto> rows = await context.ExternalListings
            .AsNoTracking()
            .Where(l => l.CarId == request.CarId)
            .OrderBy(l => l.Provider)
            .Select(l => new CarExternalListingDto(l.Provider, l.ExternalId, l.Status.ToString().ToLowerInvariant(), l.LastError, l.LastSyncedAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<CarExternalListingDto>>(rows);
    }
}
