using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Infrastructure.Integrations.MercadoLibre;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Integrations;

/// <summary>
/// sfc C1.1 / ADR C22: in Production the Data Protection keys must be protected at rest (certificate). Without one the
/// startup logs an error, and fails fast when any provider is enabled (credentials would sit next to their keys).
/// An enabled provider also needs Redis: the in-memory token bucket is per process, so several instances would each
/// grant the full limit.
/// </summary>
internal sealed class DataProtectionProductionGuard(
    IConfiguration configuration,
    ILogger<DataProtectionProductionGuard> logger,
    IHostEnvironment environment) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        if (IntegrationProviderSettings.AnyEnabled(configuration)
            && string.IsNullOrEmpty(configuration.GetConnectionString("Redis")))
        {
            throw new InvalidOperationException(
                "An integration provider is enabled but ConnectionStrings:Redis is not configured; " +
                "the in-memory rate limiter is per process and would multiply the provider limit across instances.");
        }

        if (!DataProtectionSetup.HasKeyProtection(configuration))
        {
            // Auditoría S4: el flag Enabled no es la única forma de guardar credenciales. Si hay apps de proveedor
            // registradas (client id / app id), el concesionario puede conectar aunque Enabled esté apagado.
            bool credentialsConfigured = ProviderAppsRegistered(configuration);
            if (IntegrationProviderSettings.AnyEnabled(configuration) || (environment.IsProduction() && credentialsConfigured))
            {
                throw new InvalidOperationException(
                    "Integration provider credentials can be stored but DataProtection:CertificatePath/CertificateBase64 is not configured; " +
                    "refusing to store provider credentials with unprotected keys.");
            }

            logger.LogError(
                "Data Protection keys are not protected at rest: set DataProtection__CertificatePath (or DataProtection__CertificateBase64) before enabling integrations");
        }

        return next;
    }

    /// <summary>True when at least one provider app is registered, so a dealer can connect and store a token.</summary>
    internal static bool ProviderAppsRegistered(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration[$"{MercadoLibreOptions.SectionName}:ClientId"])
        || !string.IsNullOrWhiteSpace(configuration["Integrations:Meta:AppId"]);
}
