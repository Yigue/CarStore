using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Sessions;

/// <summary>sfc B6.3 dealer switcher + sfc A4.1 verification nudge, against Postgres.</summary>
public class MyDealersEndpointTests
{
    [Fact]
    public async Task MyDealers_ListsTheAdminsDealer_AsCurrent_AndProfileExposesEmailVerified()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var response = await client.GetAsync("/api/v1/users/me/dealers");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        string current = body.GetProperty("currentDealerId").GetString()!;
        current.Should().Be(CustomWebApplicationFactory.AdminDealerId);
        body.GetProperty("dealers").EnumerateArray().Should().Contain(d => d.GetProperty("dealerId").GetString() == current);

        JsonElement me = await (await client.GetAsync("/api/v1/users/me")).Content.ReadFromJsonAsync<JsonElement>();
        me.TryGetProperty("emailVerified", out _).Should().BeTrue();
    }
}
