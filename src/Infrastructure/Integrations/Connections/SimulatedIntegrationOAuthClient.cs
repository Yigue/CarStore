using System.Text.Json;
using Application.Integrations.Connections;
using Infrastructure.Integrations.WhatsApp;
using SharedKernel;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// saas-v2 F3.8: provider stand-in for tests and demos. Any code succeeds except the literal <c>denied</c>, which
/// simulates the provider rejecting the exchange. Produces the same stored shapes the live clients do.
/// </summary>
public sealed class SimulatedIntegrationOAuthClient(string provider) : IIntegrationOAuthClient
{
    public const string RejectedCode = "denied";

    public string Provider { get; } = provider;

    public bool IsConfigured => true;

    public string? BuildAuthorizationUrl(string state) =>
        Provider == IntegrationProviders.MercadoLibre
            ? $"https://auth.simulated.test/authorization?state={Uri.EscapeDataString(state)}"
            : null;

    public Task<Result<IntegrationTokens>> ExchangeAsync(IntegrationConnectRequest request, CancellationToken cancellationToken)
    {
        if (request.Code == RejectedCode)
        {
            return Task.FromResult(Result.Failure<IntegrationTokens>(Error.Failure("Integration.ProviderRejected", "El proveedor rechazó la autorización (simulado).")));
        }

        IntegrationTokens tokens = Provider switch
        {
            IntegrationProviders.MercadoLibre => new IntegrationTokens($"sim-refresh-{request.Code}", DateTime.UtcNow.AddHours(6), "offline_access read write"),
            IntegrationProviders.WhatsApp => new IntegrationTokens(
                JsonSerializer.Serialize(new WhatsAppCredential($"sim-wa-{request.Code}", request.PhoneNumberId ?? "pn_sim", request.WabaId)),
                null,
                request.PhoneNumberId ?? "pn_sim"),
            _ => new IntegrationTokens($"sim-page-token-{request.Code}", null, request.PageId ?? "page_sim"),
        };

        return Task.FromResult(Result.Success(tokens));
    }
}
