using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2 (ADR C14): Mercado Pago settings (<c>MercadoPago:*</c>). The integration is opt-in:
/// <see cref="Enabled"/> (or a non-empty <see cref="AccessToken"/>) turns it on, and the validator fails the
/// start-up when it is on but incomplete — never a half-configured provider selling at the wrong price.
/// </summary>
public sealed class MercadoPagoOptions
{
    public const string SectionName = "MercadoPago";

    /// <summary>Production base URL; overridable so tests and sandboxes can point elsewhere.</summary>
    public string BaseUrl { get; set; } = "https://api.mercadopago.com";

    /// <summary>Seller access token (<c>APP_USR-…</c>), sent as a Bearer token. Never logged.</summary>
    public string AccessToken { get; set; } = string.Empty;

    /// <summary>Webhook signing secret from the MP developer panel (HMAC-SHA256 over the manifest).</summary>
    public string WebhookSecret { get; set; } = string.Empty;

    /// <summary>ISO currency the plans are charged in (MP preapprovals are single-currency per account).</summary>
    public string CurrencyId { get; set; } = "ARS";

    public int TrialDays { get; set; } = 14;

    /// <summary>Per-request timeout of the MP HTTP client, in seconds.</summary>
    [Range(1, 60)]
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>Extra attempts on transient failures (5xx, 429, network) — total tries = 1 + this.</summary>
    [Range(0, 5)]
    public int MaxRetries { get; set; } = 2;

    /// <summary>Maximum clock skew accepted between the signed <c>ts</c> and now (replay window), seconds.</summary>
    [Range(30, 3600)]
    public int SignatureToleranceSeconds { get; set; } = 600;

    /// <summary>Optional override of the public webhook URL registered in MP (notification_url of preapprovals).</summary>
    public string? NotificationUrl { get; set; }

    public bool? Enabled { get; set; }

    /// <summary>
    /// Uses the in-memory <see cref="SimulatedMercadoPagoClient"/> instead of the real API (demos, E2E without
    /// credentials). Ignored for the webhook secret requirement; refused when the host runs in Production.
    /// </summary>
    public bool UseSimulator { get; set; }

    /// <summary>Plan code → ARS price. A plan not listed here cannot be sold through Mercado Pago.</summary>
    public Dictionary<string, MercadoPagoPlanOptions> Plans { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled => Enabled ?? (UseSimulator || !string.IsNullOrWhiteSpace(AccessToken));
}

public sealed class MercadoPagoPlanOptions
{
    /// <summary>Monthly price, in whole currency units with up to 2 decimals (e.g. 49900.00).</summary>
    public decimal MonthlyAmount { get; set; }

    /// <summary>Optional annual price; absent → the plan is monthly only through MP.</summary>
    public decimal? AnnualAmount { get; set; }
}

public sealed class MercadoPagoOptionsValidator : IValidateOptions<MercadoPagoOptions>
{
    public ValidateOptionsResult Validate(string? name, MercadoPagoOptions options)
    {
        if (!options.IsEnabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.AccessToken) && !options.UseSimulator)
        {
            failures.Add("MercadoPago:AccessToken is required when Mercado Pago is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.WebhookSecret))
        {
            failures.Add("MercadoPago:WebhookSecret is required when Mercado Pago is enabled (webhooks are unauthenticated otherwise).");
        }

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps && !baseUri.IsLoopback)
        {
            failures.Add("MercadoPago:BaseUrl must be an absolute https URL.");
        }

        if (options.CurrencyId is not { Length: 3 })
        {
            failures.Add("MercadoPago:CurrencyId must be a 3-letter ISO currency code.");
        }

        if (options.Plans.Count == 0)
        {
            failures.Add("MercadoPago:Plans must define at least one plan with a MonthlyAmount.");
        }

        foreach (var (code, plan) in options.Plans)
        {
            if (plan.MonthlyAmount <= 0)
            {
                failures.Add($"MercadoPago:Plans:{code}:MonthlyAmount must be greater than zero.");
            }

            if (plan.AnnualAmount is <= 0)
            {
                failures.Add($"MercadoPago:Plans:{code}:AnnualAmount must be greater than zero when set.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
