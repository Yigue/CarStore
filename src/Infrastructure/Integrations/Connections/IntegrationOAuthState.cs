using System.Security.Cryptography;
using Application.Integrations.Connections;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// Redirect <c>state</c> protected with Data Protection (own purpose) and time-limited: tampering, replay past the
/// lifetime, or a state issued for another provider all fail closed.
/// </summary>
public sealed class IntegrationOAuthState(IDataProtectionProvider provider, IOptions<IntegrationOAuthOptions> options) : IIntegrationOAuthState
{
    private readonly ITimeLimitedDataProtector _protector = provider
        .CreateProtector("integrations.oauth-state.v1")
        .ToTimeLimitedDataProtector();

    public string Issue(Guid dealerId, string provider) =>
        _protector.Protect($"{dealerId:N}|{provider}", TimeSpan.FromMinutes(options.Value.StateLifetimeMinutes));

    public bool TryRead(string state, out Guid dealerId, out string provider)
    {
        dealerId = Guid.Empty;
        provider = string.Empty;
        try
        {
            string payload = _protector.Unprotect(state);
            string[] parts = payload.Split('|');
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out dealerId) || !IntegrationProviders.IsSupported(parts[1]))
            {
                return false;
            }

            provider = parts[1];
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
