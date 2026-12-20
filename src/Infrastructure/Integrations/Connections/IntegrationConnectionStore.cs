using Application.Abstractions.Data;
using Application.Abstractions.Integrations;
using Application.Integrations.Connections;
using Domain.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// Upserts the dealer's <see cref="DealerIntegration"/> row (unique per dealer and provider). Ignores the tenant filter on
/// purpose: the OAuth callback is anonymous and the dealer id is the one the signed state carries.
/// </summary>
public sealed class IntegrationConnectionStore(
    IApplicationDbContext context,
    ICredentialProtector credentialProtector,
    TimeProvider clock) : IIntegrationConnectionStore
{
    public async Task ConnectAsync(Guid dealerId, string provider, IntegrationTokens tokens, CancellationToken cancellationToken)
    {
        string encrypted = credentialProtector.Protect(tokens.StoredSecret);
        DateTime now = clock.GetUtcNow().UtcDateTime;

        DealerIntegration? existing = await context.DealerIntegrations
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(i => i.DealerId == dealerId && i.Provider == provider, cancellationToken);

        if (existing is null)
        {
            context.DealerIntegrations.Add(DealerIntegration.Connect(dealerId, provider, encrypted, tokens.Scopes, tokens.ExpiresAtUtc, now));
        }
        else
        {
            existing.UpdateCredentials(encrypted, tokens.Scopes, tokens.ExpiresAtUtc, now);
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DisconnectAsync(Guid dealerId, string provider, CancellationToken cancellationToken)
    {
        DealerIntegration? existing = await context.DealerIntegrations
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(i => i.DealerId == dealerId && i.Provider == provider, cancellationToken);

        if (existing is null || existing.Status == IntegrationStatus.Disconnected)
        {
            return false;
        }

        existing.Disconnect(clock.GetUtcNow().UtcDateTime);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
