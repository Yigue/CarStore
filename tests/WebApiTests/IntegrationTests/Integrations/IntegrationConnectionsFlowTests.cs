using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace WebApiTests.IntegrationTests.Integrations;

/// <summary>
/// saas-v2 F3.8: Configuración → Integraciones end-to-end against the simulated provider — connect, the signed
/// callback, status, the SDK connect, disconnect, and a provider refusal.
/// </summary>
public class IntegrationConnectionsFlowTests
{
    /// <summary>One server, two clients: the API client follows nothing; the redirect client keeps the 302 visible.</summary>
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

    private static string StateFrom(string authorizationUrl) =>
        Uri.UnescapeDataString(authorizationUrl.Split("state=")[1]);

    /// <summary>Starts the connect and keeps the browser-binding cookie the server set (auditoría S3).</summary>
    private static async Task<(string State, string Cookie)> StartAsync(HttpClient api, string provider)
    {
        HttpResponseMessage response = await api.GetAsync($"/api/v1/integrations/{provider}/connect");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        string cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("carstore-oauth-nonce=", StringComparison.Ordinal)).Split(';')[0];
        return (StateFrom(body!["authorizationUrl"]), cookie);
    }

    /// <summary>The provider's redirect comes back from the same browser, so the cookie travels with it.</summary>
    private static Task<HttpResponseMessage> CallbackAsync(HttpClient noRedirect, string url, string? cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return noRedirect.SendAsync(request);
    }

    private static async Task<Dictionary<string, string>> StatusesAsync(HttpClient api)
    {
        var rows = await api.GetFromJsonAsync<List<Row>>("/api/v1/integrations");
        return rows!.ToDictionary(r => r.Provider, r => r.Status);
    }

    private sealed record Row(string Provider, string Status, bool Connected, bool Configured);

    [Fact]
    public async Task Callback_WithoutTheBrowserCookie_DoesNotConnect()
    {
        // Auditoría S3: un enlace de callback abierto en otro navegador (sin la cookie del inicio) no conecta.
        await using var factory = new CustomWebApplicationFactory();
        var configured = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Integrations:OAuth:UseSimulator"] = "true" })));
        using HttpClient api = configured.CreateClient();
        IntegrationTestHelpers.SetAuthToken(api, await IntegrationTestHelpers.GetAdminTokenAsync(factory));
        using HttpClient noRedirect = configured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var (state, _) = await StartAsync(api, "mercadolibre");
        var callback = await CallbackAsync(noRedirect, $"/api/v1/integrations/mercadolibre/callback?code=ok-123&state={Uri.EscapeDataString(state)}", cookie: null);

        callback.Headers.Location!.ToString().Should().Contain("status=error");
        (await StatusesAsync(api))["mercadolibre"].Should().Be("disconnected");
    }

    [Fact]
    public async Task MercadoLibre_ConnectCallbackDisconnect_RoundTrip()
    {
        await using var factory = new CustomWebApplicationFactory();
        var configured = factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Integrations:OAuth:UseSimulator"] = "true" })));
        using HttpClient api = configured.CreateClient();
        IntegrationTestHelpers.SetAuthToken(api, await IntegrationTestHelpers.GetAdminTokenAsync(factory));
        using HttpClient noRedirect = configured.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (await StatusesAsync(api))["mercadolibre"].Should().Be("disconnected");

        var (state, cookie) = await StartAsync(api, "mercadolibre");

        var callback = await CallbackAsync(noRedirect, $"/api/v1/integrations/mercadolibre/callback?code=ok-123&state={Uri.EscapeDataString(state)}", cookie);
        callback.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callback.Headers.Location!.ToString().Should().Contain("integration=mercadolibre&status=connected");
        callback.Headers.Location!.AbsolutePath.Should().Be("/dashboard/configuracion");

        (await StatusesAsync(api))["mercadolibre"].Should().Be("connected");

        var disconnect = await api.DeleteAsync("/api/v1/integrations/mercadolibre");
        disconnect.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusesAsync(api))["mercadolibre"].Should().Be("disconnected");
    }

    [Fact]
    public async Task Callback_WithForgedState_RedirectsWithError_AndConnectsNothing()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;

        var forged = await noRedirect.GetAsync("/api/v1/integrations/mercadolibre/callback?code=ok&state=forged");

        forged.Headers.Location!.ToString().Should().Contain("status=error");
        (await StatusesAsync(api))["mercadolibre"].Should().Be("disconnected");
    }

    [Fact]
    public async Task ProviderRefusal_IsReportedAsError_AndDoesNotConnect()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;
        var (state, cookie) = await StartAsync(api, "mercadolibre");

        var refused = await CallbackAsync(noRedirect, $"/api/v1/integrations/mercadolibre/callback?code=denied&state={Uri.EscapeDataString(state)}", cookie);

        refused.Headers.Location!.ToString().Should().Contain("status=error");
        (await StatusesAsync(api))["mercadolibre"].Should().Be("disconnected");
    }

    [Fact]
    public async Task WhatsApp_EmbeddedSignup_Connects_ThroughTheSdkCode()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;

        var response = await api.PostAsJsonAsync("/api/v1/integrations/whatsapp/connect",
            new { code = "sdk-code", phoneNumberId = "pn-42", wabaId = "waba-7", pageId = (string?)null });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusesAsync(api))["whatsapp"].Should().Be("connected");
    }

    [Fact]
    public async Task UnknownProvider_IsRejected_OnEveryRoute()
    {
        var (factory, api, noRedirect) = await BuildAsync();
        await using var _f = factory;
        using var _a = api;
        using var _b = noRedirect;

        (await api.GetAsync("/api/v1/integrations/zapier/connect")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await api.DeleteAsync("/api/v1/integrations/zapier")).StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.NotFound);
    }
}
