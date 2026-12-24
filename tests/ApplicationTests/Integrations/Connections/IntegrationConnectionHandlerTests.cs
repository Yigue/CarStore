using Application.Abstractions.Tenancy;
using Application.Integrations.Connections;
using FluentAssertions;
using Moq;
using SharedKernel;
using Xunit;

namespace Application.UnitTests.Integrations.Connections;

/// <summary>saas-v2 F3.8: connect / callback / disconnect rules, with fakes for the provider, state and store.</summary>
public class IntegrationConnectionHandlerTests
{
    private sealed class FakeClients(params IIntegrationOAuthClient[] clients) : IIntegrationOAuthClientResolver
    {
        public IIntegrationOAuthClient? For(string provider) => clients.FirstOrDefault(c => c.Provider == provider);
    }

    private sealed class FakeClient(string provider, bool configured = true, string? url = "https://consent", Result<IntegrationTokens>? result = null)
        : IIntegrationOAuthClient
    {
        public string Provider { get; } = provider;
        public bool IsConfigured { get; } = configured;
        public string? BuildAuthorizationUrl(string state) => url is null ? null : $"{url}?state={state}";
        public Task<Result<IntegrationTokens>> ExchangeAsync(IntegrationConnectRequest request, CancellationToken ct) =>
            Task.FromResult(result ?? Result.Success(new IntegrationTokens($"secret-{request.Code}", null, "scope")));
    }

    private sealed class FakeState : IIntegrationOAuthState
    {
        private readonly Dictionary<string, (Guid Dealer, string Provider)> _issued = new();

        private readonly Dictionary<string, string> _nonces = new();

        public string Issue(Guid dealerId, string provider, string browserNonce)
        {
            string token = Guid.NewGuid().ToString("N");
            _issued[token] = (dealerId, provider);
            _nonces[token] = browserNonce;
            return token;
        }

        public bool TryRead(string state, out Guid dealerId, out string provider, out string browserNonce)
        {
            if (_issued.TryGetValue(state, out var v))
            {
                (dealerId, provider) = v;
                browserNonce = _nonces[state];
                return true;
            }

            dealerId = Guid.Empty;
            provider = string.Empty;
            browserNonce = string.Empty;
            return false;
        }
    }

    private sealed class FakeStore : IIntegrationConnectionStore
    {
        public List<(Guid Dealer, string Provider, string Secret)> Connected { get; } = [];
        public List<(Guid Dealer, string Provider)> Disconnected { get; } = [];
        public bool HasRow { get; set; } = true;

        public Task<bool> ConnectAsync(Guid dealerId, string provider, IntegrationTokens tokens, CancellationToken cancellationToken)
        {
            Connected.Add((dealerId, provider, tokens.StoredSecret));
            return Task.FromResult(true);
        }

        public Task<bool> DisconnectAsync(Guid dealerId, string provider, CancellationToken cancellationToken)
        {
            Disconnected.Add((dealerId, provider));
            return Task.FromResult(HasRow);
        }
    }

    private static ICurrentTenantService Tenant(Guid dealerId, bool has = true)
    {
        var m = new Mock<ICurrentTenantService>();
        m.SetupGet(t => t.HasTenant).Returns(has);
        m.SetupGet(t => t.DealerId).Returns(dealerId);
        return m.Object;
    }

    [Fact]
    public async Task Start_ReturnsConsentUrl_WithSignedState()
    {
        var dealer = Guid.NewGuid();
        var state = new FakeState();
        var sut = new StartIntegrationConnectQueryHandler(new FakeClients(new FakeClient(IntegrationProviders.MercadoLibre)), state, Tenant(dealer));

        var result = await sut.Handle(new StartIntegrationConnectQuery(IntegrationProviders.MercadoLibre), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.AuthorizationUrl.Should().StartWith("https://consent?state=");
        result.Value.BrowserNonce.Should().NotBeNullOrEmpty();
        state.TryRead(result.Value.AuthorizationUrl.Split("state=")[1], out var issuedDealer, out var provider, out var issuedNonce).Should().BeTrue();
        issuedNonce.Should().Be(result.Value.BrowserNonce);
        issuedDealer.Should().Be(dealer);
        provider.Should().Be(IntegrationProviders.MercadoLibre);
    }

    [Theory]
    [InlineData("zapier", false, true, "Integration.UnsupportedProvider")]
    [InlineData("mercadolibre", false, true, "Integration.NotConfigured")]
    [InlineData("whatsapp", true, false, "Integration.RedirectFlowOnly")]
    public async Task Start_FailsClosed_ForUnsupportedUnconfiguredOrSdkProviders(string provider, bool configured, bool hasUrl, string code)
    {
        var client = new FakeClient(provider, configured, hasUrl ? "https://consent" : null);
        var sut = new StartIntegrationConnectQueryHandler(new FakeClients(client), new FakeState(), Tenant(Guid.NewGuid()));

        var result = await sut.Handle(new StartIntegrationConnectQuery(provider), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(code);
    }

    [Fact]
    public async Task Start_WithoutTenant_IsForbidden()
    {
        var sut = new StartIntegrationConnectQueryHandler(new FakeClients(new FakeClient("mercadolibre")), new FakeState(), Tenant(Guid.Empty, has: false));
        var result = await sut.Handle(new StartIntegrationConnectQuery("mercadolibre"), default);
        result.Error.Should().Be(IntegrationConnectionErrors.NoTenant);
    }

    [Fact]
    public async Task Callback_WithValidState_ConnectsTheStatedDealer()
    {
        var dealer = Guid.NewGuid();
        var state = new FakeState();
        var token = state.Issue(dealer, IntegrationProviders.MercadoLibre, "nonce-1");
        var store = new FakeStore();
        var sut = new CompleteIntegrationCallbackCommandHandler(new FakeClients(new FakeClient("mercadolibre")), state, store);

        var result = await sut.Handle(new CompleteIntegrationCallbackCommand("mercadolibre", "code-1", token, null, "nonce-1"), default);

        result.IsSuccess.Should().BeTrue();
        store.Connected.Should().ContainSingle().Which.Should().Be((dealer, "mercadolibre", "secret-code-1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonce-de-otro-navegador")]
    public async Task Callback_WithoutTheBrowsersNonce_DoesNotConnect(string? cookieNonce)
    {
        // Auditoría S3: un enlace de callback que no llega desde el navegador que inició la conexión no conecta nada.
        var dealer = Guid.NewGuid();
        var state = new FakeState();
        var token = state.Issue(dealer, IntegrationProviders.MercadoLibre, "nonce-1");
        var store = new FakeStore();
        var sut = new CompleteIntegrationCallbackCommandHandler(new FakeClients(new FakeClient("mercadolibre")), state, store);

        var result = await sut.Handle(new CompleteIntegrationCallbackCommand("mercadolibre", "code-1", token, null, cookieNonce), default);

        result.Error.Should().Be(IntegrationConnectionErrors.InvalidState);
        store.Connected.Should().BeEmpty();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("tampered")]
    [InlineData("other-provider")]
    public async Task Callback_RejectsMissingTamperedOrCrossProviderState(string scenario)
    {
        var state = new FakeState();
        string token = scenario == "other-provider"
            ? state.Issue(Guid.NewGuid(), IntegrationProviders.Meta, "nonce-1")
            : scenario == "tampered" ? "forged" : string.Empty;
        var store = new FakeStore();
        var sut = new CompleteIntegrationCallbackCommandHandler(new FakeClients(new FakeClient("mercadolibre")), state, store);

        var result = await sut.Handle(new CompleteIntegrationCallbackCommand("mercadolibre", "code", token, null, "nonce-1"), default);

        result.Error.Should().Be(IntegrationConnectionErrors.InvalidState);
        store.Connected.Should().BeEmpty();
    }

    [Fact]
    public async Task Callback_WhenDealerDeniesConsent_StoresNothing()
    {
        var state = new FakeState();
        var store = new FakeStore();
        var sut = new CompleteIntegrationCallbackCommandHandler(new FakeClients(new FakeClient("mercadolibre")), state, store);

        var result = await sut.Handle(new CompleteIntegrationCallbackCommand("mercadolibre", null, "any", "access_denied", "nonce-1"), default);

        result.Error.Should().Be(IntegrationConnectionErrors.Denied);
        store.Connected.Should().BeEmpty();
    }

    [Fact]
    public async Task Callback_WhenProviderRejectsCode_DoesNotConnect()
    {
        var dealer = Guid.NewGuid();
        var state = new FakeState();
        var token = state.Issue(dealer, IntegrationProviders.MercadoLibre, "nonce-1");
        var rejected = new FakeClient("mercadolibre", result: Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "no")));
        var store = new FakeStore();
        var sut = new CompleteIntegrationCallbackCommandHandler(new FakeClients(rejected), state, store);

        var result = await sut.Handle(new CompleteIntegrationCallbackCommand("mercadolibre", "bad", token, null, "nonce-1"), default);

        result.Error.Code.Should().Be("Integration.ProviderRejected");
        store.Connected.Should().BeEmpty();
    }

    [Fact]
    public async Task CompleteSdkFlow_ConnectsWithTheTenantDealer()
    {
        var dealer = Guid.NewGuid();
        var store = new FakeStore();
        var sut = new CompleteIntegrationConnectCommandHandler(new FakeClients(new FakeClient("whatsapp")), store, Tenant(dealer));

        var result = await sut.Handle(new CompleteIntegrationConnectCommand("whatsapp",
            new IntegrationConnectRequest("c1", PhoneNumberId: "pn1")), default);

        result.IsSuccess.Should().BeTrue();
        store.Connected.Should().ContainSingle(c => c.Dealer == dealer && c.Provider == "whatsapp");
    }

    [Fact]
    public async Task CompleteSdkFlow_WithoutCode_IsRejected()
    {
        var store = new FakeStore();
        var sut = new CompleteIntegrationConnectCommandHandler(new FakeClients(new FakeClient("meta")), store, Tenant(Guid.NewGuid()));

        var result = await sut.Handle(new CompleteIntegrationConnectCommand("meta", new IntegrationConnectRequest(" ")), default);

        result.Error.Should().Be(IntegrationConnectionErrors.MissingParameters);
        store.Connected.Should().BeEmpty();
    }

    [Fact]
    public async Task Disconnect_WithoutRow_IsNotFound_AndWithRowDelegatesToStore()
    {
        var dealer = Guid.NewGuid();
        var store = new FakeStore { HasRow = false };
        var sut = new DisconnectIntegrationCommandHandler(store, Tenant(dealer));

        var notFound = await sut.Handle(new DisconnectIntegrationCommand("meta"), default);
        notFound.IsFailure.Should().BeTrue();
        notFound.Error.Code.Should().Be("Integration.NotFound");

        store.HasRow = true;
        (await sut.Handle(new DisconnectIntegrationCommand("meta"), default)).IsSuccess.Should().BeTrue();
        store.Disconnected.Should().HaveCount(2).And.OnlyContain(d => d.Dealer == dealer);
    }

    [Fact]
    public async Task Disconnect_RejectsUnknownProvider()
    {
        var sut = new DisconnectIntegrationCommandHandler(new FakeStore(), Tenant(Guid.NewGuid()));
        (await sut.Handle(new DisconnectIntegrationCommand("zapier"), default)).Error.Should().Be(IntegrationConnectionErrors.UnsupportedProvider);
    }
}
