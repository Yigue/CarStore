using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;
using Domain.Billing;

namespace Application.Dealers.Provision;

/// <summary>
/// Atomically provisions a new dealer tenant (DealerSettings row) and its first Admin user.
/// The two writes are wrapped in a single EF Core transaction; on any failure both rows roll back.
/// </summary>
public sealed record ProvisionDealerCommand(
    string DealerName,
    string Subdomain,
    string AdminEmail,
    string AdminPassword,
    string AdminFirstName,
    string AdminLastName,
    string? AcceptedTermsVersion = null,
    string? AcceptanceIp = null,
    string? AcceptanceUserAgent = null,
    /// <summary>spr PR 1.1 (ADR B1): optional plan code, validated against <c>IPlanCatalog</c>. Null → default plan.</summary>
    string? PlanCode = null,
    /// <summary>
    /// spr PR 3.3 (ADR B10): carried through for audit/traceability. The actual CAPTCHA verification
    /// already happened in <c>CaptchaEndpointFilter</c> BEFORE this command was dispatched — the
    /// handler does not re-verify it.
    /// </summary>
    string? CaptchaToken = null,
    /// <summary>saas-v2 F1 (D2): monthly or annual billing for the first checkout. Annual falls back to monthly when the plan has no annual price.</summary>
    BillingInterval Interval = BillingInterval.Monthly,
    /// <summary>saas-v2 F2.4: payment method picked on the sign-up form. Default Stripe keeps existing callers unchanged.</summary>
    BillingProvider Provider = BillingProvider.Stripe) : ICommand<ProvisionDealerResponse>;