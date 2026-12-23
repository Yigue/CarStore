using Infrastructure.Integrations.Meta;
using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Integrations.Connections;

/// <summary>
/// saas-v2 F3.8: <c>UseSimulator</c> swaps every provider's token exchange for the in-process simulator, so the whole
/// connect/callback/disconnect flow runs without provider apps. Refused in Production (see DI).
/// </summary>
public sealed class IntegrationOAuthOptions
{
    public const string SectionName = "Integrations:OAuth";

    public bool UseSimulator { get; set; }

    /// <summary>Minutes a redirect <c>state</c> stays valid (the consent screen must be finished within this).</summary>
    [Range(1, 60)]
    public int StateLifetimeMinutes { get; set; } = 10;
}

/// <summary>
/// Meta app (Facebook Login + WhatsApp Embedded Signup + Lead Ads share one app). Registration is F3.1 (owner).
/// </summary>
public sealed class MetaOAuthOptions
{
    public const string SectionName = "Integrations:Meta";

    public string AppId { get; set; } = string.Empty;

    public string AppSecret { get; set; } = string.Empty;

    public string GraphVersion { get; set; } = MetaGraphApi.Version;

    public string GraphBaseUrl { get; set; } = MetaGraphApi.BaseUrl;
}
