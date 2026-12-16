using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Sessions;

/// <summary>saas-v2 F5.4: closing a session invalidates its token immediately, end to end.</summary>
public class UserSessionEndpointTests
{
    private sealed record LoginResponse(string Token);
    private sealed record SessionDto(Guid Id, string Device, string? IpAddress, DateTime CreatedAtUtc, DateTime ExpiresAtUtc, bool IsCurrent);
    private sealed record RevokeOthersResponse(int Revoked);

    private const string Password = "Password1!";

    private static async Task<string> RegisterAsync(CustomWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        string email = $"sess_{Guid.NewGuid():N}@example.com";
        var register = new
        {
            Email = email,
            FirstName = "Sesion",
            LastName = "Prueba",
            Password,
            AcceptedTermsVersion = "2026-10-01",
            DealerId = Guid.Parse(CustomWebApplicationFactory.AdminDealerId)
        };
        (await client.PostAsJsonAsync("/api/v1/users/register", register, IntegrationTestHelpers.JsonOptions)).EnsureSuccessStatusCode();
        return email;
    }

    private static async Task<HttpClient> LoginAsync(CustomWebApplicationFactory factory, string email, string userAgent)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        var response = await client.PostAsJsonAsync("/api/v1/users/login", new { Email = email, Password }, IntegrationTestHelpers.JsonOptions);
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(IntegrationTestHelpers.JsonOptions);
        IntegrationTestHelpers.SetAuthToken(client, login!.Token);
        return client;
    }

    private static async Task<List<SessionDto>> ListAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/users/me/sessions");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<List<SessionDto>>(IntegrationTestHelpers.JsonOptions))!;
    }

    [Fact]
    public async Task RevokingASession_MakesItsTokenFail_WhileTheOtherKeepsWorking()
    {
        await using var factory = new CustomWebApplicationFactory();
        string email = await RegisterAsync(factory);
        HttpClient laptop = await LoginAsync(factory, email, "Mozilla/5.0 (Windows NT 10.0) Chrome/120.0");
        HttpClient phone = await LoginAsync(factory, email, "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0) Safari/604.1");

        List<SessionDto> sessions = await ListAsync(laptop);
        sessions.Should().HaveCount(2);
        SessionDto current = sessions.Single(s => s.IsCurrent);
        current.Device.Should().Be("Chrome en Windows");
        SessionDto other = sessions.Single(s => !s.IsCurrent);
        other.Device.Should().Be("Safari en iOS");

        (await laptop.DeleteAsync($"/api/v1/users/me/sessions/{other.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await phone.GetAsync("/api/v1/users/me/sessions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ListAsync(laptop)).Should().ContainSingle(s => s.IsCurrent);
    }

    [Fact]
    public async Task RevokeOthers_KeepsOnlyTheCallersSession()
    {
        await using var factory = new CustomWebApplicationFactory();
        string email = await RegisterAsync(factory);
        HttpClient a = await LoginAsync(factory, email, "Mozilla/5.0 (Macintosh; Mac OS X) Firefox/121.0");
        HttpClient b = await LoginAsync(factory, email, "Mozilla/5.0 (Linux; Android 14) Chrome/120.0");
        HttpClient c = await LoginAsync(factory, email, "Mozilla/5.0 (Windows NT 10.0) Edg/120.0");

        var response = await c.PostAsync("/api/v1/users/me/sessions/revoke-others", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<RevokeOthersResponse>(IntegrationTestHelpers.JsonOptions))!.Revoked.Should().Be(2);

        (await a.GetAsync("/api/v1/users/me/sessions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await b.GetAsync("/api/v1/users/me/sessions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ListAsync(c)).Should().ContainSingle();
    }

    [Fact]
    public async Task CannotRevokeSomeoneElsesSession()
    {
        await using var factory = new CustomWebApplicationFactory();
        HttpClient mine = await LoginAsync(factory, await RegisterAsync(factory), "Mozilla/5.0 (Windows NT 10.0) Chrome/120.0");
        HttpClient theirs = await LoginAsync(factory, await RegisterAsync(factory), "Mozilla/5.0 (Windows NT 10.0) Chrome/120.0");
        Guid theirSession = (await ListAsync(theirs)).Single().Id;

        (await mine.DeleteAsync($"/api/v1/users/me/sessions/{theirSession}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await theirs.GetAsync("/api/v1/users/me/sessions")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
