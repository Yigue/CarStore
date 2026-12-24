using Application.Abstractions.Tenancy;
using Application.Integrations.MercadoLibre;
using Domain.Cars;
using Domain.Cars.Attributes;
using Domain.Integrations;
using Domain.Shared.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using Xunit;

namespace Application.UnitTests.Integrations.MercadoLibre;

/// <summary>Auditoría B7: reactivar un aviso pausado con el precio actual del auto.</summary>
public sealed class ReactivateMercadoLibreListingCommandHandlerTests
{
    private readonly Guid _dealerId = Guid.NewGuid();

    private static TestApplicationDbContext CreateContext(Guid dealerId) =>
        new(new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, dealerId);

    private static Car NewCar(Guid dealerId, decimal price = 9_500_000m)
    {
        var marca = new Marca("Ford");
        var modelo = new Modelo("Ka", marca.Id);
        return new Car(
            dealerId, marca, modelo, Color.Black, TypeCar.Sedan, StatusCar.New, StatusServiceCar.Disponible,
            4, 5, 1600, 12000, 2020, "AAA111", "Ford Ka", price, DateTime.UtcNow,
            FuelType.Gasolina, false, Transmission.Manual, null, null);
    }

    private sealed class Gateway : IMercadoLibreListingGateway
    {
        public Result PriceUpdate { get; init; } = Result.Success();
        public int Calls { get; private set; }
        public decimal? LastPrice { get; private set; }

        public Task<Result<string>> CreateItemAsync(Guid dealerId, MercadoLibreItemDraft draft, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken ct)
        {
            Calls++;
            LastPrice = price;
            return Task.FromResult(PriceUpdate);
        }
    }

    private sealed class Tenant(Guid dealerId) : ICurrentTenantService
    {
        public Guid DealerId { get; } = dealerId;
        public bool HasTenant => true;
    }

    private ReactivateMercadoLibreListingCommandHandler Handler(TestApplicationDbContext db, Gateway gateway) =>
        new(db, gateway, new Tenant(_dealerId), TimeProvider.System);

    [Fact]
    public async Task PausedListing_IsReactivated_WithTheCurrentPrice()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId, price: 8_750_000m);
        db.Cars.Add(car);
        var listing = ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA1", DateTime.UtcNow);
        listing.MarkPaused(DateTime.UtcNow);
        db.ExternalListings.Add(listing);
        await db.SaveChangesAsync();
        var gateway = new Gateway();

        var result = await Handler(db, gateway).Handle(new ReactivateMercadoLibreListingCommand(car.Id), default);

        result.IsSuccess.Should().BeTrue();
        gateway.LastPrice.Should().Be(8_750_000m);
        (await db.ExternalListings.SingleAsync()).Status.Should().Be(ExternalListingStatus.Active);
    }

    [Fact]
    public async Task ProviderRefusal_KeepsTheListingPaused()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        db.Cars.Add(car);
        var listing = ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA1", DateTime.UtcNow);
        listing.MarkPaused(DateTime.UtcNow);
        db.ExternalListings.Add(listing);
        await db.SaveChangesAsync();
        var gateway = new Gateway { PriceUpdate = Result.Failure(Error.Failure("MercadoLibre.PriceUpdateFailed", "no")) };

        var result = await Handler(db, gateway).Handle(new ReactivateMercadoLibreListingCommand(car.Id), default);

        result.IsFailure.Should().BeTrue();
        (await db.ExternalListings.SingleAsync()).Status.Should().Be(ExternalListingStatus.Paused, "no es verdad que esté activo si el proveedor no lo aceptó");
    }

    [Fact]
    public async Task SoldCar_CannotBeReactivated()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        car.MarkAsSold(DateTime.UtcNow);
        db.Cars.Add(car);
        var listing = ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA1", DateTime.UtcNow);
        listing.MarkPaused(DateTime.UtcNow);
        db.ExternalListings.Add(listing);
        await db.SaveChangesAsync();
        var gateway = new Gateway();

        var result = await Handler(db, gateway).Handle(new ReactivateMercadoLibreListingCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.CarNotAvailable);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task WithoutAPausedListing_Fails()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new Gateway();

        var result = await Handler(db, gateway).Handle(new ReactivateMercadoLibreListingCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.NoPausedListing);
        gateway.Calls.Should().Be(0);
    }
}
