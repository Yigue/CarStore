using System.Net;
using System.Text;
using Application.Integrations.Connections;
using FluentAssertions;
using Infrastructure.Integrations.Connections;
using Infrastructure.Integrations.MercadoLibre;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace InfrastructureTests.Integrations.Connections;

/// <summary>saas-v2 F3.8: state signing, live code exchanges against a stubbed provider, and the simulator guard.</summary>
public class IntegrationOAuthTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Read while the request is alive: the client disposes its form content after the call returns.
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return respond(request);
        }
    }

    private static IHttpClientFactory Factory(HttpMessageHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        return factory.Object;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public void State_RoundTrips_AndRejectsTamperingAndExpiry()
    {
        var provider = new EphemeralDataProtectionProvider();
        var dealer = Guid.NewGuid();
        var sut = new IntegrationOAuthState(provider, Options.Create(new IntegrationOAuthOptions { StateLifetimeMinutes = 10 }));

        string state = sut.Issue(dealer, IntegrationProviders.MercadoLibre, "nonce-abc");
        sut.TryRead(state, out var readDealer, out var readProvider, out var readNonce).Should().BeTrue();
        readDealer.Should().Be(dealer);
        readProvider.Should().Be(IntegrationProviders.MercadoLibre);
        readNonce.Should().Be("nonce-abc", "the browser nonce travels inside the signed state (auditoría S3)");

        sut.TryRead(state[..^2] + "xx", out _, out _, out _).Should().BeFalse("tampered state must fail");
        new IntegrationOAuthState(new EphemeralDataProtectionProvider(), Options.Create(new IntegrationOAuthOptions()))
            .TryRead(state, out _, out _, out _).Should().BeFalse("a state from another key ring must fail");
        sut.TryRead("not-a-state", out _, out _, out _).Should().BeFalse();

        string fresh = sut.Issue(dealer, IntegrationProviders.Meta, "nonce-xyz");
        sut.TryRead(fresh, out _, out _, out _).Should().BeTrue("still within its lifetime");
    }

    [Fact]
    public async Task MercadoLibre_Exchange_StoresTheRefreshToken_AndSendsAuthorizationCodeGrant()
    {
        var handler = new StubHandler(_ => Json("{\"access_token\":\"a\",\"refresh_token\":\"rt-1\",\"expires_in\":21600,\"scope\":\"read write\"}"));
        var options = Options.Create(new MercadoLibreOptions
        {
            ClientId = "app", ClientSecret = "shh", RedirectUri = "https://api.example/integrations/mercadolibre/callback",
        });
        var sut = new MercadoLibreOAuthClient(Factory(handler), options);

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("the-code"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.StoredSecret.Should().Be("rt-1");
        result.Value.Scopes.Should().Be("read write");
        string sent = handler.Bodies.Single();
        sent.Should().Contain("grant_type=authorization_code").And.Contain("code=the-code");
    }

    [Fact]
    public async Task MercadoLibre_Exchange_FailsWhenProviderRefuses_OrOmitsRefreshToken()
    {
        var options = Options.Create(new MercadoLibreOptions { ClientId = "a", ClientSecret = "b", RedirectUri = "https://x" });

        var refused = new MercadoLibreOAuthClient(Factory(new StubHandler(_ => Json("{}", HttpStatusCode.BadRequest))), options);
        (await refused.ExchangeAsync(new IntegrationConnectRequest("c"), default)).IsFailure.Should().BeTrue();

        var noRefresh = new MercadoLibreOAuthClient(Factory(new StubHandler(_ => Json("{\"access_token\":\"a\"}"))), options);
        (await noRefresh.ExchangeAsync(new IntegrationConnectRequest("c"), default)).Error.Code.Should().Be("Integration.ProviderRejected");
    }

    [Fact]
    public async Task WhatsApp_Exchange_BuildsTheCredentialJson_AndNeedsAPhoneNumber()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/phone_numbers", StringComparison.Ordinal) ? Json("{\"data\":[{\"id\":\"pn-9\"}]}") : Json("{\"access_token\":\"wa-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.WhatsApp, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var ok = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PhoneNumberId: "pn-9", WabaId: "waba-1"), default);

        ok.IsSuccess.Should().BeTrue();
        ok.Value.Scopes.Should().Be("pn-9");
        ok.Value.StoredSecret.Should().Contain("\"AccessToken\":\"wa-token\"").And.Contain("\"PhoneNumberId\":\"pn-9\"");

        var missing = await sut.ExchangeAsync(new IntegrationConnectRequest("code"), default);
        missing.Error.Should().Be(IntegrationConnectionErrors.MissingParameters);
    }

    [Fact]
    public async Task Meta_LeadAds_StoresTheChosenPagesToken_NotTheUsersToken()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.Contains("/me/accounts")
            ? Json("{\"data\":[{\"id\":\"111\",\"access_token\":\"page-111\"},{\"id\":\"222\",\"access_token\":\"page-222\"}]}")
            : Json("{\"access_token\":\"user-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.Meta, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PageId: "222"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.StoredSecret.Should().Be("page-222");
        result.Value.Scopes.Should().Be("222", "the leadgen webhook finds the dealer by page id");
    }

    [Fact]
    public async Task Meta_LeadAds_RejectsAPageTheUserDoesNotManage()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.Contains("/me/accounts")
            ? Json("{\"data\":[{\"id\":\"111\",\"access_token\":\"p\"}]}")
            : Json("{\"access_token\":\"user-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.Meta, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PageId: "999"), default);

        result.Error.Code.Should().Be("Integration.PageNotAuthorized");
    }

    [Fact]
    public async Task WhatsApp_Exchange_RejectsANumberThatIsNotInTheAuthorizedWaba()
    {
        // Auditoría S2: un número ajeno al WABA autorizado no se acepta, ni se suscribe.
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/phone_numbers", StringComparison.Ordinal)
            ? Json("{\"data\":[{\"id\":\"otro-numero\"}]}")
            : Json("{\"access_token\":\"wa-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.WhatsApp, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PhoneNumberId: "pn-9", WabaId: "waba-1"), default);

        result.Error.Code.Should().Be("Integration.PhoneNumberNotOwned");
        handler.Bodies.Count.Should().Be(2, "token exchange and phone check only; no subscription for a number that is not ours");
    }

    [Fact]
    public async Task WhatsApp_Exchange_SubscribesTheWaba_ToMessageWebhooks()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/phone_numbers", StringComparison.Ordinal) ? Json("{\"data\":[{\"id\":\"pn-9\"}]}") : r.RequestUri!.AbsolutePath.EndsWith("/subscribed_apps", StringComparison.Ordinal)
            ? Json("{\"success\":true}")
            : Json("{\"access_token\":\"wa-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.WhatsApp, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PhoneNumberId: "pn-9", WabaId: "waba-1"), default);

        result.IsSuccess.Should().BeTrue();
        handler.Bodies.Should().Contain(b => b == string.Empty, "the subscription is a POST without a form body");
        handler.Bodies.Count.Should().Be(3, "token exchange, phone number check and subscription");
    }

    [Fact]
    public async Task WhatsApp_Exchange_FailsWhenTheWabaCannotBeSubscribed()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/phone_numbers", StringComparison.Ordinal) ? Json("{\"data\":[{\"id\":\"pn-9\"}]}") : r.RequestUri!.AbsolutePath.EndsWith("/subscribed_apps", StringComparison.Ordinal)
            ? Json("{\"error\":{\"message\":\"denied\"}}", HttpStatusCode.Forbidden)
            : Json("{\"access_token\":\"wa-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.WhatsApp, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PhoneNumberId: "pn-9", WabaId: "waba-1"), default);

        result.Error.Code.Should().Be("Integration.SubscriptionFailed");
        result.Error.Description.Should().NotContain("denied", "provider details are not echoed to the user");
    }

    [Fact]
    public async Task Meta_LeadAds_SubscribesThePage_ToLeadgen()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.Contains("/me/accounts")
            ? Json("{\"data\":[{\"id\":\"222\",\"access_token\":\"page-222\"}]}")
            : r.RequestUri!.AbsolutePath.EndsWith("/subscribed_apps", StringComparison.Ordinal)
                ? Json("{\"success\":true}")
                : Json("{\"access_token\":\"user-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.Meta, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PageId: "222"), default);

        result.IsSuccess.Should().BeTrue();
        handler.Bodies.Should().Contain(b => b.Contains("subscribed_fields=leadgen", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Meta_LeadAds_FailsWhenThePageCannotBeSubscribed()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.Contains("/me/accounts")
            ? Json("{\"data\":[{\"id\":\"222\",\"access_token\":\"page-222\"}]}")
            : r.RequestUri!.AbsolutePath.EndsWith("/subscribed_apps", StringComparison.Ordinal)
                ? Json("{\"error\":{}}", HttpStatusCode.BadRequest)
                : Json("{\"access_token\":\"user-token\"}"));
        var sut = new MetaGraphOAuthClient(IntegrationProviders.Meta, Factory(handler),
            Options.Create(new MetaOAuthOptions { AppId = "1", AppSecret = "s" }));

        var result = await sut.ExchangeAsync(new IntegrationConnectRequest("code", PageId: "222"), default);

        result.Error.Code.Should().Be("Integration.SubscriptionFailed");
    }

    [Fact]
    public void Resolver_RefusesTheSimulatorInProduction()
    {
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns(Environments.Production);
        var sut = new IntegrationOAuthClientResolver(
            Options.Create(new IntegrationOAuthOptions { UseSimulator = true }), env.Object, []);

        Action act = () => sut.For(IntegrationProviders.MercadoLibre);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Resolver_ReturnsNull_ForUnknownProvider()
    {
        var env = new Mock<IHostEnvironment>();
        var sut = new IntegrationOAuthClientResolver(Options.Create(new IntegrationOAuthOptions { UseSimulator = true }), env.Object, []);
        sut.For("zapier").Should().BeNull();
    }
}
