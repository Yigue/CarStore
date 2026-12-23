using Microsoft.Extensions.Configuration;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace WebApiTests.IntegrationTests.Integrations;

/// <summary>
/// Auditoría B5: Meta verifica la URL del webhook de WhatsApp con un GET (hub.challenge) antes de entregar eventos.
/// Sin esa ruta la suscripción no se completa.
/// </summary>
public class WhatsAppWebhookVerificationTests
{
    private const string Route = "/api/v1/integrations/whatsapp/webhook";

    private static async Task<(CustomWebApplicationFactory Factory, HttpClient Client)> BuildAsync()
    {
        var factory = new CustomWebApplicationFactory();
        var configured = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["WhatsApp:VerifyToken"] = "verify-me-123" })));
        return (factory, configured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));
    }

    [Fact]
    public async Task Subscribe_WithMatchingToken_EchoesChallenge()
    {
        var (factory, client) = await BuildAsync();
        await using var _ = factory;

        HttpResponseMessage response = await client.GetAsync(
            $"{Route}?hub.mode=subscribe&hub.verify_token=verify-me-123&hub.challenge=987654");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("987654");
    }

    [Fact]
    public async Task Subscribe_WithWrongToken_IsForbidden()
    {
        var (factory, client) = await BuildAsync();
        await using var _ = factory;

        HttpResponseMessage response = await client.GetAsync(
            $"{Route}?hub.mode=subscribe&hub.verify_token=wrong&hub.challenge=987654");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Subscribe_WhenNoVerifyTokenConfigured_IsForbidden()
    {
        await using var factory = new CustomWebApplicationFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        HttpResponseMessage response = await client.GetAsync($"{Route}?hub.mode=subscribe&hub.verify_token=&hub.challenge=1");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
