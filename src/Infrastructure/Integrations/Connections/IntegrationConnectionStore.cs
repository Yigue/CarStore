using Application.Abstractions.Data;
using Application.Abstractions.Integrations;
using Application.Integrations.Connections;
using Domain.Integrations;
using System.Text.Json;
using Infrastructure.Integrations.WhatsApp;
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
    public async Task<bool> ConnectAsync(Guid dealerId, string provider, IntegrationTokens tokens, CancellationToken cancellationToken)
    {
        if (provider == IntegrationProviders.WhatsApp && !string.IsNullOrWhiteSpace(tokens.Scopes)
            && await IsWhatsAppNumberClaimedByAnotherDealerAsync(dealerId, tokens.Scopes, cancellationToken))
        {
            return false;
        }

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
        return true;
    }

    private async Task<bool> IsWhatsAppNumberClaimedByAnotherDealerAsync(Guid dealerId, string phoneNumberId, CancellationToken ct)
    {
        List<DealerIntegration> others = await context.DealerIntegrations
            .IgnoreQueryFilters()
            .Where(i => i.Provider == IntegrationProviders.WhatsApp && i.DealerId != dealerId && i.Status == IntegrationStatus.Connected)
            .ToListAsync(ct);

        foreach (DealerIntegration other in others)
        {
            if (other.EncryptedCredentials is null)
            {
                continue;
            }

            WhatsAppCredential? credential = JsonSerializer.Deserialize<WhatsAppCredential>(credentialProtector.Unprotect(other.EncryptedCredentials));
            if (credential?.PhoneNumberId == phoneNumberId)
            {
                return true;
            }
        }

        return false;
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
