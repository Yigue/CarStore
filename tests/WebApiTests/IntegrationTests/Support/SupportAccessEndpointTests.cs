using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Support;

/// <summary>F6.2: the support-access grant runs against real Postgres (migration + tenant filter smoke test).</summary>
public class SupportAccessEndpointTests
{
    [Fact]
    public async Task Admin_CanGrant_List_AndRevoke_SupportAccess()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var grant = await client.PostAsJsonAsync("/api/v1/dealer/support-access",
            new { durationHours = 24, reason = "Revisar configuración del landing" });
        grant.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonElement created = await grant.Content.ReadFromJsonAsync<JsonElement>();
        created.GetProperty("durationHours").GetInt32().Should().Be(24);
        created.GetProperty("isActive").GetBoolean().Should().BeTrue();
        string grantId = created.GetProperty("id").GetString()!;

        var secondGrant = await client.PostAsJsonAsync("/api/v1/dealer/support-access",
            new { durationHours = 4, reason = "otro" });
        secondGrant.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var list = await client.GetAsync("/api/v1/dealer/support-access");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = await list.Content.ReadFromJsonAsync<JsonElement>();
        items.GetArrayLength().Should().Be(1);

        var revoke = await client.PostAsync($"/api/v1/dealer/support-access/{grantId}/revoke", null);
        revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Grant_RejectsDurationOutsideOneToSeventyTwoHours()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var response = await client.PostAsJsonAsync("/api/v1/dealer/support-access",
            new { durationHours = 100, reason = "motivo" });

        response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task SupportAccess_RequiresAuthentication()
    {
        await using var factory = new CustomWebApplicationFactory();

        var response = await factory.CreateClient().GetAsync("/api/v1/dealer/support-access");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PlatformDealerHistory_RequiresLiveSupportConsent()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetSuperAdminTokenAsync(factory));

        // No grant exists for this dealer: the super-admin cannot read its history.
        var blocked = await client.GetAsync($"/api/v1/platform/audit-logs?dealerId={Guid.NewGuid()}");
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
