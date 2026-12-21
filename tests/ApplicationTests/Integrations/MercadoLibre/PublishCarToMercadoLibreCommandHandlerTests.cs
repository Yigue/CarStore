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

/// <summary>saas-v2 F3.6: publish rules before the gateway call, and the ExternalListing record after it.</summary>
public sealed class PublishCarToMercadoLibreCommandHandlerTests
{
    private readonly Guid _dealerId = Guid.NewGuid();

    private static TestApplicationDbContext CreateContext(Guid dealerId)
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestApplicationDbContext(options, dealerId);
    }

    private static Car NewCar(Guid dealerId, decimal price = 9_500_000m, string currency = "ARS")
    {
        var marca = new Marca("Ford");
        var modelo = new Modelo("Ka", marca.Id);
        var car = new Car(
            dealerId, marca, modelo, Color.Black, TypeCar.Sedan, StatusCar.New, StatusServiceCar.Disponible,
            4, 5, 1600, 12000, 2020, "AAA111", "Ford Ka", price, DateTime.UtcNow,
            FuelType.Gasolina, false, Transmission.Manual, null, currency == "ARS" ? null : CurrencyCode.Parse(currency));
        return car;
    }

    private static void AddImage(Car car, string url, int order = 0) =>
        car.Images.Add(new CarImage(car.Id, url, order == 0, order));

    private sealed class FakeGateway : IMercadoLibreListingGateway
    {
        public int Calls { get; private set; }
        public MercadoLibreItemDraft? LastDraft { get; private set; }
        public Result<string> Result { get; init; } = SharedKernel.Result.Success("MLA123");

        public Task<Result<string>> CreateItemAsync(Guid dealerId, MercadoLibreItemDraft draft, CancellationToken cancellationToken)
        {
            Calls++;
            LastDraft = draft;
            return Task.FromResult(Result);
        }
    }

    private sealed class Tenant(Guid dealerId, bool hasTenant = true) : ICurrentTenantService
    {
        public Guid DealerId { get; } = dealerId;
        public bool HasTenant { get; } = hasTenant;
    }

    private static PublishCarToMercadoLibreCommandHandler Handler(TestApplicationDbContext db, FakeGateway gateway, ICurrentTenantService tenant) =>
        new(db, gateway, tenant, TimeProvider.System);

    [Fact]
    public async Task Publishes_WithTitleAttributesAndPhotos_AndRecordsTheListing()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg", 0);
        AddImage(car, "https://cdn.example.com/2.jpg", 1);
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be("MLA123");
        gateway.Calls.Should().Be(1);
        gateway.LastDraft!.Title.Should().Be("Ford Ka 2020");
        gateway.LastDraft.CurrencyId.Should().Be("ARS");
        gateway.LastDraft.PictureUrls.Should().Equal("https://cdn.example.com/1.jpg", "https://cdn.example.com/2.jpg");
        gateway.LastDraft.Attributes["BRAND"].Should().Be("Ford");
        gateway.LastDraft.Attributes["KILOMETERS"].Should().Be("12000 km");

        ExternalListing listing = await db.ExternalListings.SingleAsync();
        listing.Provider.Should().Be("mercadolibre");
        listing.ExternalId.Should().Be("MLA123");
        listing.CarId.Should().Be(car.Id);
    }

    [Fact]
    public async Task NoTenant_Fails_WithoutCallingTheProvider()
    {
        await using var db = CreateContext(_dealerId);
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(Guid.Empty, hasTenant: false)).Handle(new PublishCarToMercadoLibreCommand(Guid.NewGuid()), default);

        result.Error.Should().Be(MercadoLibreListingErrors.NoTenant);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task UnknownCar_Fails()
    {
        await using var db = CreateContext(_dealerId);
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(Guid.NewGuid()), default);

        result.Error.Should().Be(MercadoLibreListingErrors.CarNotFound);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AlreadyPublished_Fails_WithoutSecondItem()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        db.ExternalListings.Add(ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA1", DateTime.UtcNow));
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.AlreadyPublished);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task NonArsPrice_Fails()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId, price: 10_000m, currency: "USD");
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.CurrencyNotSupported);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task NoPhotos_Fails()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.NoPhotos);
        gateway.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("http://cdn.example.com/1.jpg")]
    [InlineData("/uploads/1.jpg")]
    public async Task NonHttpsPhoto_Fails_BecauseMercadoLibreCannotFetchIt(string url)
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, url);
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.Error.Should().Be(MercadoLibreListingErrors.PhotoNotPublic);
        gateway.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ProviderFailure_IsReturned_AndNoListingIsRecorded()
    {
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway { Result = Result.Failure<string>(Error.Failure("MercadoLibre.PublishFailed", "boom")) };

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.Error.Code.Should().Be("MercadoLibre.PublishFailed");
        (await db.ExternalListings.CountAsync()).Should().Be(0);
    }
}
