using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Dashboard;

/// <summary>Dealer dashboard insights run their queries against real Postgres (translation smoke test).</summary>
public class DashboardInsightsEndpointTests
{
    [Fact]
    public async Task GetInsights_ReturnsEveryBlock_ForTheAdminDealer()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var response = await client.GetAsync("/api/v1/dashboard/insights");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        foreach (string block in new[] { "thisMonth", "lastMonth", "inventory", "leadSources", "topSalespeople", "topModels", "attention" })
        {
            body.TryGetProperty(block, out _).Should().BeTrue(block);
        }
    }

    [Fact]
    public async Task GetInsights_RequiresAuthentication()
    {
        await using var factory = new CustomWebApplicationFactory();

        var response = await factory.CreateClient().GetAsync("/api/v1/dashboard/insights");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
