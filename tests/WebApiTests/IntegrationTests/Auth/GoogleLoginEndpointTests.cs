using System.Net;
using System.Net.Http.Json;
using FluentAssertions;

namespace WebApiTests.IntegrationTests.Auth;

/// <summary>saas-v2 F5.3: the Google sign-in endpoint is anonymous and stays off until a client ID is configured.</summary>
public class GoogleLoginEndpointTests
{
    [Fact]
    public async Task GoogleLogin_WhenNotConfigured_IsRejectedWithoutSession()
    {
        await using var factory = new CustomWebApplicationFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/users/login/google", new { idToken = "anything" });

        response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        string body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("\"token\"");
    }
}
