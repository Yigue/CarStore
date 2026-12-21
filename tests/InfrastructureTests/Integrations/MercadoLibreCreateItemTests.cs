using System.Net;
using System.Text.Json;
using Application.Abstractions.Integrations;
using Application.Abstractions.Tenancy;
using Application.Integrations.MercadoLibre;
using Domain.Integrations;
using FluentAssertions;
using Infrastructure.Database;
using Infrastructure.Integrations;
using Infrastructure.Integrations.MercadoLibre;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SharedKernel;
using Xunit;

namespace InfrastructureTests.Integrations;

/// <summary>saas-v2 F3.6: publishing a car creates the MercadoLibre item with the dealer's token. HTTP is stubbed.</summary>
public sealed class MercadoLibreCreateItemTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ApplicationDbContext _db;
    private readonly ICredentialProtector _protector = new DataProtectionCredentialProtector(new EphemeralDataProtectionProvider());
    private readonly Guid _dealerId = Guid.NewGuid();

    public MercadoLibreCreateItemTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .UseSnakeCaseNamingConvention()
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning))
            .Options;
        _db = new ApplicationDbContext(options, new NoOpPublisher(), new NoTenant());
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static MercadoLibreItemDraft Draft() => new(
        "Ford Ka 2020", 9_500_000m, "ARS",
        ["https://cdn.example.com/a.jpg"],
        new Dictionary<string, string> { ["BRAND"] = "Ford", ["MODEL"] = "Ka", ["VEHICLE_YEAR"] = "2020", ["KILOMETERS"] = "12000 km" });

    private async Task SeedConnectedAsync()
    {
        _db.DealerIntegrations.Add(DealerIntegration.Connect(
            _dealerId, "mercadolibre", _protector.Protect("refresh-1"), "read write", null, DateTime.UtcNow));
        await _db.SaveChangesAsync();
    }

    private MercadoLibreClient Client(Func<HttpRequestMessage, HttpResponseMessage> itemResponse, string? categoryId, out List<(string Body, string? Auth)> sent)
    {
        var captured = new List<(string Body, string? Auth)>();
        sent = captured;
        var handler = new StubHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth/token", StringComparison.Ordinal))
            {
                return Json(new { access_token = "APP_USR-token", refresh_token = "refresh-2", expires_in = 21600 });
            }

            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync();
            captured.Add((body, request.Headers.Authorization?.ToString()));
            return itemResponse(request);
        });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(MercadoLibreClient.HttpClientName)).Returns(new HttpClient(handler));
        return new MercadoLibreClient(
            factory.Object, _db, _protector,
            Options.Create(new MercadoLibreOptions { ClientId = "a", ClientSecret = "b", ApiBaseUrl = "https://api.mercadolibre.com", DefaultCategoryId = categoryId, DefaultListingTypeId = "free" }),
            new FakeClock(), NullLogger<MercadoLibreClient>.Instance);
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body)) };

    [Fact]
    public async Task Success_PostsTheItem_WithTheDealersToken_AndReturnsTheId()
    {
        await SeedConnectedAsync();
        var sut = Client(_ => Json(new { id = "MLA999" }), "MLA1744", out var sent);

        var result = await sut.CreateItemAsync(_dealerId, Draft(), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be("MLA999");
        sent.Should().ContainSingle();
        sent[0].Auth.Should().Be("Bearer APP_USR-token");
        using var doc = JsonDocument.Parse(sent[0].Body);
        doc.RootElement.GetProperty("category_id").GetString().Should().Be("MLA1744");
        doc.RootElement.GetProperty("currency_id").GetString().Should().Be("ARS");
        doc.RootElement.GetProperty("listing_type_id").GetString().Should().Be("free");
        doc.RootElement.GetProperty("pictures")[0].GetProperty("source").GetString().Should().Be("https://cdn.example.com/a.jpg");
        doc.RootElement.GetProperty("attributes").EnumerateArray().Select(a => a.GetProperty("id").GetString())
            .Should().Contain(new[] { "BRAND", "MODEL", "VEHICLE_YEAR", "KILOMETERS" });
    }

    [Fact]
    public async Task NoCategoryConfigured_FailsBeforeAnyCall()
    {
        await SeedConnectedAsync();
        var sut = Client(_ => Json(new { id = "x" }), categoryId: null, out var sent);

        var result = await sut.CreateItemAsync(_dealerId, Draft(), default);

        result.Error.Code.Should().Be("MercadoLibre.CategoryNotConfigured");
        sent.Should().BeEmpty();
    }

    [Fact]
    public async Task NotConnected_Fails()
    {
        var sut = Client(_ => Json(new { id = "x" }), "MLA1744", out _);
        (await sut.CreateItemAsync(_dealerId, Draft(), default)).Error.Code.Should().Be("MercadoLibre.NotConnected");
    }

    [Fact]
    public async Task ProviderRejection_IsReported_WithoutEchoingItsBody()
    {
        await SeedConnectedAsync();
        var sut = Client(_ => Json(new { message = "secret-detail-from-provider" }, HttpStatusCode.BadRequest), "MLA1744", out _);

        var result = await sut.CreateItemAsync(_dealerId, Draft(), default);

        result.Error.Code.Should().Be("MercadoLibre.PublishFailed");
        result.Error.Description.Should().Contain("400").And.NotContain("secret-detail-from-provider");
    }

    private sealed class FakeClock : IDateTimeProvider
    {
        public DateTime UtcNow { get; } = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }

    private sealed class NoTenant : ICurrentTenantService
    {
        public Guid DealerId => Guid.Empty;
        public bool HasTenant => false;
    }

    private sealed class NoOpPublisher : MediatR.IPublisher
    {
        public Task Publish(object notification, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : MediatR.INotification => Task.CompletedTask;
    }
}
