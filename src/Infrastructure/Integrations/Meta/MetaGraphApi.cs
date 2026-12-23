namespace Infrastructure.Integrations.Meta;

/// <summary>
/// Versión de la Graph API de Meta que usan todos los clientes (WhatsApp, Lead Ads y el intercambio de OAuth).
/// Una sola constante evita que los clientes queden en versiones distintas; cada versión retirada deja de responder.
/// </summary>
public static class MetaGraphApi
{
    public const string Version = "v26.0";
    public const string BaseUrl = "https://graph.facebook.com";
}
