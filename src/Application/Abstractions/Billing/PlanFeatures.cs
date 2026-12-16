namespace Application.Abstractions.Billing;

/// <summary>
/// saas-v2 F1: feature flags a plan can include (<c>Stripe:Plans:{code}:Features</c>). Gated routes use
/// <c>.RequireFeature(PlanFeatures.X)</c>; the frontend reads the same names from <c>GET billing/plans</c>.
/// </summary>
public static class PlanFeatures
{
    /// <summary>Outbound webhooks (create/update subscriptions).</summary>
    public const string Webhooks = "webhooks";

    /// <summary>More than the main branch.</summary>
    public const string MultiBranch = "multi_branch";

    /// <summary>Marketplace / messaging integrations (MercadoLibre, Meta, WhatsApp).</summary>
    public const string Integrations = "integrations";

    /// <summary>Public API keys.</summary>
    public const string ApiAccess = "api_access";
}
