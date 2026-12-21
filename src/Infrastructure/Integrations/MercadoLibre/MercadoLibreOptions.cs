using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Integrations.MercadoLibre;

/// <summary>
/// sfc C1.2 / ADR C25: MercadoLibre's own OAuth2 app registration (one shared app, many dealer
/// accounts connect to it individually via <c>DealerIntegration</c>) plus the REST API base used
/// both for the push connector (pause/close) and the inbound webhook's pull-to-confirm.
/// </summary>
public sealed class MercadoLibreOptions
{
    public const string SectionName = "Integrations:MercadoLibre";

    [Required(AllowEmptyStrings = false)]
    public string ClientId { get; set; } = string.Empty;

    [Required(AllowEmptyStrings = false)]
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>MercadoLibre's REST API — same host for OAuth token exchange and resource calls.</summary>
    public string ApiBaseUrl { get; set; } = "https://api.mercadolibre.com";

    /// <summary>saas-v2 F3.2: consent screen (per country site; Argentina by default).</summary>
    public string AuthorizationUrl { get; set; } = "https://auth.mercadolibre.com.ar/authorization";

    /// <summary>saas-v2 F3.2: must match the redirect URI registered in the MercadoLibre app exactly.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>saas-v2 F3.6: MercadoLibre category for cars (e.g. the autos category of the site). Owner validates in F3.1.</summary>
    public string? DefaultCategoryId { get; set; }

    /// <summary>saas-v2 F3.6: listing type of the published item (site-specific; owner validates in F3.1).</summary>
    public string DefaultListingTypeId { get; set; } = "free";
}
