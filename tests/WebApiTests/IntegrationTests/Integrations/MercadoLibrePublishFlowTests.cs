using System.Net;
using System.Net.Http.Json;
using Domain.Cars;
using Domain.Cars.Attributes;
using FluentAssertions;
using Infrastructure.Database;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace WebApiTests.IntegrationTests.Integrations;

/// <summary>
/// saas-v2 F3.6 / F3.8: "conecta MeLi de prueba → publica un auto" end-to-end against the simulated provider:
/// connect, signed callback, publish, duplicate publish refused, and the car's listing status.
/// </summary>
public class MercadoLibrePublishFlowTests
{
    private sealed record CreateResponse(Guid id);
    private sealed record PublishResponse(string externalId);
    private sealed record ListingRow(string Provider, string ExternalId, string Status, string? LastError, DateTime LastSyncedAtUtc);

    private static async Task<(CustomWebApplicationFactory Factory, HttpClient Api, HttpClient NoRedirect)> BuildAsync()
    {
        var factory = new CustomWebApplicationFactory();
        var configured = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Integrations:OAuth:UseSimulator"] = "true" })));
        string token = await IntegrationTestHelpers.GetAdminTokenAsync(factory);
        HttpClient api = configured.CreateClient();
        IntegrationTestHelpers.SetAuthToken(api, token);
        return (factory, api, configured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));
    }

    /// <summary>Creates a car through the API, then gives it a public https photo (uploads go to object storage, not under test here).</summary>
    private static async Task<Guid> CreateCarWithPhotoAsync(CustomWebApplicationFactory factory, HttpClient api)
    {
        Guid marcaId, modeloId;
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var marca = await context.Marca.FirstAsync(m => m.Nombre == "Toyota");
            marcaId = marca.Id;
            modeloId = (await context.Modelo.FirstAsync(m => m.MarcaId == marca.Id && m.Nombre == "Corolla")).Id;
        }

        var response = await api.PostAsJsonAsync("/api/v1/cars", new
        {
            Marca = marcaId,
            Modelo = modeloId,
            Color = (int)Color.White,
            CarType = (int)TypeCar.Sedan,
            CarStatus = (int)StatusCar.New,
            ServiceCar = (int)StatusServiceCar.Disponible,
            CantidadPuertas = 4,
            CantidadAsientos = 5,
            Cilindrada = 2000,
            Kilometraje = 12000,
            Anio = 2020,
            Patente = "MLP123",
            Descripcion = "Publicable",
            Precio = 9500000m
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        Guid carId = (await response.Content.ReadFromJsonAsync<CreateResponse>(IntegrationTestHelpers.JsonOptions))!.id;

        using var photoScope = factory.Services.CreateScope();
        var db = photoScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.CarImages.Add(new Domain.Cars.CarImage(carId, "https://cdn.example.com/corolla.jpg", isCover: true, displayOrder: 0));
        await db.SaveChangesAsync();
        return carId;
    }

    private static async Task ConnectMercadoLibreAsync(HttpClient api, HttpClient noRedirect)
    {
        HttpResponseMessage connectResponse = await api.GetAsync("/api/v1/integrations/mercadolibre/connect");
        var connect = await connectResponse.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        string state = Uri.UnescapeDataString(connect!["authorizationUrl"].Split("state=")[1]);
        // Auditoría S3: el callback vuelve desde el mismo navegador, así que lleva la cookie del inicio.
        string cookie = connectResponse.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        var callbackRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/integrations/mercadolibre/callback?code=ok-publish&state={Uri.EscapeDataString(state)}");
        callbackRequest.Headers.Add("Cookie", cookie);
        var callback = await noRedirect.SendAsync(callbackRequest);
        callback.Headers.Location!.ToString().Should().Contain("status=connected");
    }

    [Fact]
    public async Task ConnectThenPublish_CreatesTheListing_AndRefusesADuplicate()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;
        await ConnectMercadoLibreAsync(api, noRedirect);
        Guid carId = await CreateCarWithPhotoAsync(factory, api);

        var publish = await api.PostAsync($"/api/v1/cars/{carId}/mercadolibre/publish", null);

        publish.StatusCode.Should().Be(HttpStatusCode.Created);
        var published = await publish.Content.ReadFromJsonAsync<PublishResponse>(IntegrationTestHelpers.JsonOptions);
        published!.externalId.Should().StartWith("MLA-SIM-");

        var duplicate = await api.PostAsync($"/api/v1/cars/{carId}/mercadolibre/publish", null);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var listings = await api.GetFromJsonAsync<List<ListingRow>>(
            $"/api/v1/cars/{carId}/external-listings", IntegrationTestHelpers.JsonOptions);
        listings.Should().ContainSingle();
        listings![0].Provider.Should().Be("mercadolibre");
        listings[0].ExternalId.Should().Be(published.externalId);
    }

    [Fact]
    public async Task Publish_WithoutAConnection_IsRefused_AndCreatesNoListing()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;
        Guid carId = await CreateCarWithPhotoAsync(factory, api);

        var publish = await api.PostAsync($"/api/v1/cars/{carId}/mercadolibre/publish", null);

        publish.StatusCode.Should().NotBe(HttpStatusCode.Created);
        var listings = await api.GetFromJsonAsync<List<ListingRow>>(
            $"/api/v1/cars/{carId}/external-listings", IntegrationTestHelpers.JsonOptions);
        listings.Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_ForAnUnknownCar_Returns404()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;
        await ConnectMercadoLibreAsync(api, noRedirect);

        var publish = await api.PostAsync($"/api/v1/cars/{Guid.NewGuid()}/mercadolibre/publish", null);

        publish.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
