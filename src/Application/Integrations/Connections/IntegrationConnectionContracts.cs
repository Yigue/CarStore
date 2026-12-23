using SharedKernel;

namespace Application.Integrations.Connections;

/// <summary>saas-v2 F3: the providers a dealer can connect from Configuración → Integraciones.</summary>
public static class IntegrationProviders
{
    public const string MercadoLibre = "mercadolibre";
    public const string WhatsApp = "whatsapp";
    public const string Meta = "meta";

    public static readonly IReadOnlyList<string> All = [MercadoLibre, WhatsApp, Meta];

    public static bool IsSupported(string? provider) =>
        provider is not null && All.Contains(provider, StringComparer.Ordinal);
}

/// <summary>
/// What the browser hands over after the provider's consent screen (authorization code) or after WhatsApp
/// Embedded Signup / Meta's login dialog (code plus the ids the SDK reports).
/// </summary>
public sealed record IntegrationConnectRequest(string Code, string? PhoneNumberId = null, string? WabaId = null, string? PageId = null);

/// <summary>
/// Result of a successful code exchange. <see cref="StoredSecret"/> is what gets protected at rest: the refresh token
/// (MercadoLibre), a JSON credential (WhatsApp) or the page access token (Meta). <see cref="Scopes"/> carries the
/// provider-side key the inbound webhooks look the dealer up by (Meta page id, WhatsApp phone number id).
/// </summary>
public sealed record IntegrationTokens(string StoredSecret, DateTime? ExpiresAtUtc, string Scopes);

/// <summary>One provider's OAuth / embedded-signup leg. Implementations live in Infrastructure.</summary>
public interface IIntegrationOAuthClient
{
    string Provider { get; }

    /// <summary>False until the provider app is registered and configured (client id/secret, redirect URI).</summary>
    bool IsConfigured { get; }

    /// <summary>Consent URL for redirect-based providers; null for SDK-driven flows that send a code instead.</summary>
    string? BuildAuthorizationUrl(string state);

    Task<Result<IntegrationTokens>> ExchangeAsync(IntegrationConnectRequest request, CancellationToken cancellationToken);
}

/// <summary>Resolves the client for a provider at call time (simulated or live, per configuration).</summary>
public interface IIntegrationOAuthClientResolver
{
    IIntegrationOAuthClient? For(string provider);
}

/// <summary>
/// Signed, expiring <c>state</c> for redirect flows (CSRF protection plus the dealer the callback belongs to).
/// The callback is anonymous, so the dealer can only come from here.
/// </summary>
public interface IIntegrationOAuthState
{
    string Issue(Guid dealerId, string provider);

    bool TryRead(string state, out Guid dealerId, out string provider);
}

/// <summary>Persists a connection. Implemented in Infrastructure because the callback has no tenant to filter by.</summary>
public interface IIntegrationConnectionStore
{
    /// <summary>
    /// Stores the credentials. Returns false (and stores nothing) when the provider account is already
    /// connected by another dealer (auditoría S2: a WhatsApp number can belong to one dealer only).
    /// </summary>
    Task<bool> ConnectAsync(Guid dealerId, string provider, IntegrationTokens tokens, CancellationToken cancellationToken);

    Task<bool> DisconnectAsync(Guid dealerId, string provider, CancellationToken cancellationToken);
}

public static class IntegrationConnectionErrors
{
    public static readonly Error AccountAlreadyConnected = Error.Conflict(
        "Integration.AccountAlreadyConnected",
        "Esa cuenta ya está conectada a otro concesionario.");

    public static readonly Error UnsupportedProvider = Error.Validation("Integration.UnsupportedProvider", "Ese proveedor no está disponible.");
    public static readonly Error NotConfigured = Error.Failure("Integration.NotConfigured", "La integración todavía no está configurada en este entorno.");
    public static readonly Error RedirectFlowOnly = Error.Validation("Integration.RedirectFlowOnly", "Este proveedor se conecta desde su asistente, no con una redirección.");
    public static readonly Error InvalidState = Error.Validation("Integration.InvalidState", "La sesión de conexión venció o no es válida. Volvé a intentarlo.");
    public static readonly Error Denied = Error.Validation("Integration.Denied", "Cancelaste la autorización. No se conectó nada.");
    public static readonly Error NoTenant = Error.Forbidden("Integration.NoTenant", "No hay un concesionario activo en la sesión.");
    public static readonly Error MissingParameters = Error.Validation("Integration.MissingParameters", "Faltan datos para completar la conexión.");
}

public sealed record IntegrationStatusDto(
    string Provider,
    string Status,
    bool Connected,
    DateTime? TokenExpiresAtUtc,
    string? LastError,
    DateTime? UpdatedAtUtc,
    bool Configured);
