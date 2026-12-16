using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Onboarding;

/// <summary>saas-v2 F4.1: the dashboard loads the checklist for every dealer user, so it must never 500.</summary>
public class OnboardingEndpointTests
{
    [Fact]
    public async Task GetOnboarding_ReturnsTheChecklist_ForTheSeededAdmin()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        var response = await client.GetAsync("/api/v1/onboarding");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("totalCount").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task OnboardingActions_AreRecorded()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetAdminTokenAsync(factory));

        (await client.PostAsync("/api/v1/onboarding/public-site-visited", null)).IsSuccessStatusCode.Should().BeTrue();
        (await client.PostAsync("/api/v1/onboarding/dismiss", null)).IsSuccessStatusCode.Should().BeTrue();

        JsonElement body = await (await client.GetAsync("/api/v1/onboarding")).Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("dismissed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SaasMetrics_RunAgainstPostgres_ForTheSuperAdmin()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();
        IntegrationTestHelpers.SetAuthToken(client, await IntegrationTestHelpers.GetSuperAdminTokenAsync(factory));

        var response = await client.GetAsync("/api/v1/platform/metrics/saas?windowDays=30");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }
}
