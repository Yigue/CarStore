using Application.Integrations.Connections;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// Picks live or simulated clients per resolution from <see cref="IntegrationOAuthOptions"/> (read through IOptions so
/// hosts and tests can switch it without a rebuild). The simulator is refused in Production.
/// </summary>
public sealed class IntegrationOAuthClientResolver(
    IOptions<IntegrationOAuthOptions> oauth,
    IHostEnvironment environment,
    IEnumerable<IIntegrationOAuthClient> liveClients) : IIntegrationOAuthClientResolver
{
    private readonly Dictionary<string, IIntegrationOAuthClient> _live = liveClients.ToDictionary(c => c.Provider);

    public IIntegrationOAuthClient? For(string provider)
    {
        if (!IntegrationProviders.IsSupported(provider))
        {
            return null;
        }

        if (!oauth.Value.UseSimulator)
        {
            return _live.GetValueOrDefault(provider);
        }

        if (environment.IsProduction())
        {
            throw new InvalidOperationException("Integrations:OAuth:UseSimulator must not be enabled in Production.");
        }

        return new SimulatedIntegrationOAuthClient(provider);
    }
}
