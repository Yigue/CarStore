using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Notifications;

/// <summary>In-app notifications run their queries against real Postgres (translation smoke test).</summary>
public class NotificationEndpointTests
{
    [Fact]
    public async Task List_And_ReadAll_Work_ForTheAdmin()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var list = await client.GetAsync("/api/v1/notifications");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonElement body = await list.Content.ReadFromJsonAsync<JsonElement>();
        body.TryGetProperty("unreadCount", out _).Should().BeTrue();
        body.TryGetProperty("items", out _).Should().BeTrue();

        var readAll = await client.PostAsync("/api/v1/notifications/read-all", null);
        readAll.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task List_RequiresAuthentication()
    {
        await using var factory = new CustomWebApplicationFactory();

        var response = await factory.CreateClient().GetAsync("/api/v1/notifications");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
