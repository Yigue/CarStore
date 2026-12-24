using Application.Abstractions.Storage;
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

        public Result PriceUpdate { get; init; } = SharedKernel.Result.Success();
        public int PriceUpdates { get; private set; }
        public decimal? LastPrice { get; private set; }

        public Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken cancellationToken)
        {
            PriceUpdates++;
            LastPrice = price;
            return Task.FromResult(PriceUpdate);
        }
    }

    private sealed class Tenant(Guid dealerId, bool hasTenant = true) : ICurrentTenantService
    {
        public Guid DealerId { get; } = dealerId;
        public bool HasTenant { get; } = hasTenant;
    }

    private sealed class FakeStorage : IStorageService
    {
        public List<string> Presigned { get; } = [];

        public Task<Uri> GetPresignedUrlAsync(string objectKey, TimeSpan ttl, CancellationToken ct)
        {
            Presigned.Add(objectKey);
            return Task.FromResult(new Uri($"https://storage.example.com/{objectKey}?X-Signed=1"));
        }

        public Task<string> UploadFileAsync(Stream stream, string objectKey, string contentType, long? size, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteFileAsync(string objectKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string objectKey, CancellationToken ct) => throw new NotSupportedException();
        public Task<(string Url, IReadOnlyDictionary<string, string> Fields)> GeneratePresignedPostAsync(string objectKey, string contentType, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]?> ReadHeadAsync(string objectKey, int count, CancellationToken ct) => throw new NotSupportedException();
        public Task<long?> GetObjectSizeAsync(string objectKey, CancellationToken ct) => throw new NotSupportedException();
    }

    private static PublishCarToMercadoLibreCommandHandler Handler(
        TestApplicationDbContext db, FakeGateway gateway, ICurrentTenantService tenant, IStorageService? storage = null) =>
        new(db, gateway, tenant, storage ?? new FakeStorage(), TimeProvider.System);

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
        // Un alta que el proveedor rechaza no deja ningún aviso: la reserva se borra.
        (await db.ExternalListings.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SoldOrReservedCar_CannotBePublished()
    {
        // Auditoría B6: un auto vendido o reservado no aparece a la venta.
        foreach (StatusServiceCar status in new[] { StatusServiceCar.Vendido, StatusServiceCar.Reservado })
        {
            await using var db = CreateContext(_dealerId);
            Car car = NewCar(_dealerId);
            if (status == StatusServiceCar.Vendido) car.MarkAsSold(DateTime.UtcNow); else car.Reserve(DateTime.UtcNow);
            AddImage(car, "https://cdn.example.com/1.jpg");
            db.Cars.Add(car);
            await db.SaveChangesAsync();
            var gateway = new FakeGateway();

            var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

            result.Error.Should().Be(MercadoLibreListingErrors.CarNotAvailable, status.ToString());
            gateway.Calls.Should().Be(0);
        }
    }

    [Fact]
    public async Task UploadedPhoto_IsPublishedThroughATemporaryStorageLink()
    {
        // Auditoría B2: una foto subida solo tiene ObjectKey; antes fallaba con PhotoNotPublic.
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        car.Images.Add(CarImage.Create(Guid.NewGuid(), car.Id, "cars/d/c/1.jpg", "image/jpeg", 1024, 0, isCover: true));
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway();
        var storage = new FakeStorage();

        var result = await Handler(db, gateway, new Tenant(_dealerId), storage).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.IsSuccess.Should().BeTrue();
        storage.Presigned.Should().Equal("cars/d/c/1.jpg");
        gateway.LastDraft!.PictureUrls.Should().ContainSingle()
            .Which.Should().StartWith("https://storage.example.com/cars/d/c/1.jpg");
    }

    [Fact]
    public async Task RepublishAfterClose_ReusesTheRow_InsteadOfFailingOnTheUniqueIndex()
    {
        // Auditoría B3: antes, republicar un aviso cerrado daba 500 por el índice único (DealerId, Provider, CarId).
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        ExternalListing old = ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA-OLD", DateTime.UtcNow);
        old.MarkClosed(DateTime.UtcNow);
        db.ExternalListings.Add(old);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway { Result = Result.Success("MLA-NEW") };

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.IsSuccess.Should().BeTrue();
        ExternalListing listing = await db.ExternalListings.SingleAsync();
        listing.Id.Should().Be(old.Id, "the closed row is reused");
        listing.ExternalId.Should().Be("MLA-NEW");
        listing.Status.Should().Be(ExternalListingStatus.Active);
        listing.LastError.Should().BeNull();
    }

    [Fact]
    public async Task Reservation_IsCommittedBeforeTheProviderIsCalled()
    {
        // Auditoría B3: la fila en "publishing" existe antes de la llamada al proveedor, así que un segundo pedido ve el auto reservado.
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        await db.SaveChangesAsync();
        var seenDuringCall = new List<ExternalListingStatus>();
        var gateway = new ObservingGateway(() => seenDuringCall.Add(db.ExternalListings.Select(l => l.Status).Single()));

        var result = await new PublishCarToMercadoLibreCommandHandler(db, gateway, new Tenant(_dealerId), new FakeStorage(), TimeProvider.System)
            .Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.IsSuccess.Should().BeTrue();
        seenDuringCall.Should().Equal(ExternalListingStatus.Publishing);
        (await db.ExternalListings.SingleAsync()).Status.Should().Be(ExternalListingStatus.Active);
    }

    private sealed class ObservingGateway(Action onCall) : IMercadoLibreListingGateway
    {
        public Task<Result<string>> CreateItemAsync(Guid dealerId, MercadoLibreItemDraft draft, CancellationToken cancellationToken)
        {
            onCall();
            return Task.FromResult(SharedKernel.Result.Success("MLA-OBS"));
        }

        public Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken cancellationToken) =>
            Task.FromResult(SharedKernel.Result.Success());
    }

    [Fact]
    public async Task RepublishRejectedByProvider_LeavesTheListingClosed_WithTheError()
    {
        // Auditoría B3: si la republicación falla, el aviso anterior queda cerrado y con el motivo, y puede reintentarse.
        await using var db = CreateContext(_dealerId);
        Car car = NewCar(_dealerId);
        AddImage(car, "https://cdn.example.com/1.jpg");
        db.Cars.Add(car);
        ExternalListing old = ExternalListing.Create(_dealerId, car.Id, "mercadolibre", "MLA-OLD", DateTime.UtcNow);
        old.MarkClosed(DateTime.UtcNow);
        db.ExternalListings.Add(old);
        await db.SaveChangesAsync();
        var gateway = new FakeGateway { Result = Result.Failure<string>(Error.Failure("MercadoLibre.PublishFailed", "boom")) };

        var result = await Handler(db, gateway, new Tenant(_dealerId)).Handle(new PublishCarToMercadoLibreCommand(car.Id), default);

        result.IsFailure.Should().BeTrue();
        ExternalListing row = await db.ExternalListings.SingleAsync();
        row.Status.Should().Be(ExternalListingStatus.Closed);
        row.LastError.Should().Contain("boom");
    }
}
