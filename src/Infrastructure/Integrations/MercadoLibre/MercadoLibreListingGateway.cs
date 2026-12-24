using Application.Abstractions.Data;
using Application.Integrations.MercadoLibre;
using Domain.Integrations;
using Infrastructure.Integrations.Connections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SharedKernel;

namespace Infrastructure.Integrations.MercadoLibre;

/// <summary>
/// saas-v2 F3.6/F3.8: live MercadoLibre client, or an in-process stand-in when <c>Integrations:OAuth:UseSimulator</c> is on
/// (refused in Production). The stand-in still requires a connected dealer, so the connect → publish path is exercised.
/// </summary>
public sealed class MercadoLibreListingGateway(
    IOptions<IntegrationOAuthOptions> oauth,
    IHostEnvironment environment,
    MercadoLibreClient live,
    IApplicationDbContext context,
    Application.Abstractions.Integrations.IIntegrationProviderSettings providerSettings) : IMercadoLibreListingGateway
{
    private static long _sequence;

    public async Task<Result<string>> CreateItemAsync(Guid dealerId, MercadoLibreItemDraft draft, CancellationToken cancellationToken)
    {
        if (!oauth.Value.UseSimulator)
        {
            // Auditoría B8: con el proveedor apagado no se publica; pausar y cerrar tampoco se despachan (mismo flag).
            if (!providerSettings.IsEnabled("MercadoLibre"))
            {
                return Result.Failure<string>(Error.Failure("MercadoLibre.Disabled", "La integración con MercadoLibre está deshabilitada en este entorno."));
            }

            return await live.CreateItemAsync(dealerId, draft, cancellationToken);
        }

        if (environment.IsProduction())
        {
            throw new InvalidOperationException("Integrations:OAuth:UseSimulator must not be enabled in Production.");
        }

        bool connected = await context.DealerIntegrations
            .IgnoreQueryFilters()
            .AnyAsync(i => i.DealerId == dealerId && i.Provider == "mercadolibre" && i.Status == IntegrationStatus.Connected, cancellationToken);
        if (!connected)
        {
            return Result.Failure<string>(Error.Failure("MercadoLibre.NotConnected", "Conectá MercadoLibre desde Configuración → Integraciones."));
        }

        return Result.Success($"MLA-SIM-{Interlocked.Increment(ref _sequence)}");
    }

    public async Task<Result> UpdatePriceAsync(Guid dealerId, string externalId, decimal price, CancellationToken cancellationToken)
    {
        if (!oauth.Value.UseSimulator)
        {
            if (!providerSettings.IsEnabled("MercadoLibre"))
            {
                return Result.Failure(Error.Failure("MercadoLibre.Disabled", "La integración con MercadoLibre está deshabilitada en este entorno."));
            }

            return await live.UpdatePriceAsync(dealerId, externalId, price, cancellationToken);
        }

        if (environment.IsProduction())
        {
            throw new InvalidOperationException("Integrations:OAuth:UseSimulator must not be enabled in Production.");
        }

        return Result.Success();
    }
}
