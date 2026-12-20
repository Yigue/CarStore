using Application.Abstractions.Billing;
using Domain.Billing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>What an MP webhook actually carries: a topic and a resource id — never the state itself.</summary>
public sealed record MercadoPagoNotification(string Type, string DataId, string? Action, string? RequestId);

/// <summary>
/// saas-v2 F2.2 (ADR C14): turns a Mercado Pago notification into the provider-neutral <see cref="BillingEvent"/>
/// the domain already understands. Unlike Stripe, MP only sends "resource X changed", so translating needs
/// one authenticated read of the resource — which also means a forged notification can never inject state
/// (the payload is re-fetched from MP, never trusted).
/// <para>
/// Event ids are <c>mp:{kind}:{resource id}:{version}</c> (≤ 64 chars, the idempotency table's limit): the
/// same state redelivered maps to the same id (deduplicated) while a newer state of the same resource gets
/// a new one. <c>external_reference</c> is <c>{dealerId}:{planCode}</c>; MP has no "price", so the plan code
/// plays that role in <see cref="SubscriptionChanged.PriceId"/>.
/// </para>
/// </summary>
public sealed class MercadoPagoBillingEventTranslator
{
    public const string PreapprovalTopic = "subscription_preapproval";
    public const string AuthorizedPaymentTopic = "subscription_authorized_payment";
    public const string PaymentTopic = "payment";

    private readonly IMercadoPagoClient _client;
    private readonly ILogger<MercadoPagoBillingEventTranslator> _logger;
    private readonly MercadoPagoOptions _options;

    public MercadoPagoBillingEventTranslator(
        IMercadoPagoClient client,
        IOptions<MercadoPagoOptions> options,
        ILogger<MercadoPagoBillingEventTranslator> logger)
    {
        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Null when the notification is real but changes nothing we model (e.g. a scheduled charge).</summary>
    public Task<BillingEvent?> TranslateAsync(MercadoPagoNotification notification, CancellationToken ct = default)
    {
        return notification.Type switch
        {
            PreapprovalTopic => TranslatePreapprovalAsync(notification.DataId, ct),
            AuthorizedPaymentTopic => TranslateAuthorizedPaymentAsync(notification.DataId, ct),
            PaymentTopic => TranslatePaymentAsync(notification.DataId, ct),
            _ => Task.FromResult<BillingEvent?>(null)
        };
    }

    public static bool IsSupportedTopic(string? type) =>
        type is PreapprovalTopic or AuthorizedPaymentTopic or PaymentTopic;

    /// <summary><c>"{dealerId}:{planCode}"</c> — the reference stored on the preapproval at checkout.</summary>
    public static string BuildExternalReference(Guid dealerId, string planCode, BillingInterval interval = BillingInterval.Monthly) =>
        $"{dealerId:N}:{planCode}:{(interval == BillingInterval.Annual ? "y" : "m")}";

    public static (Guid? DealerId, string PlanCode) ParseExternalReference(string? externalReference)
    {
        if (string.IsNullOrWhiteSpace(externalReference))
        {
            return (null, DealerSubscription.DefaultPlanCode);
        }

        var parts = externalReference.Split(':');
        var dealer = Guid.TryParseExact(parts[0], "N", out var id) ? id : (Guid?)null;
        var plan = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : DealerSubscription.DefaultPlanCode;
        return (dealer, plan);
    }

    private async Task<BillingEvent?> TranslatePreapprovalAsync(string id, CancellationToken ct)
    {
        var pre = await _client.GetPreapprovalAsync(id, ct)
            ?? throw new MercadoPagoApiException(404, $"Mercado Pago preapproval {id} not found (notification ahead of the resource?).");

        var (dealerId, planCode) = ParseExternalReference(pre.ExternalReference);
        var (periodStart, periodEnd) = Period(pre);
        var status = pre.Status.ToLowerInvariant() switch
        {
            "authorized" => "active",
            "pending" => "incomplete",
            // "paused" = MP stopped charging after failed retries or the payer paused it → dunning path.
            "paused" => "past_due",
            "cancelled" => "canceled",
            _ => null
        };

        if (status is null)
        {
            _logger.LogInformation("Ignoring Mercado Pago preapproval {Id} with unmapped status {Status}.", id, pre.Status);
            return null;
        }

        return new SubscriptionChanged(
            ProviderEventId: $"mp:preapproval:{pre.Id}:{Version(pre.LastModified)}",
            OccurredAtUtc: pre.LastModified,
            CustomerId: pre.PayerId ?? $"mp_payer_{pre.Id}",
            SubscriptionId: pre.Id,
            ProviderStatus: status,
            PeriodStart: periodStart,
            PeriodEnd: periodEnd,
            TrialEnd: null,
            PriceId: planCode,
            DealerId: dealerId,
            PlanCode: planCode,
            Provider: BillingProvider.MercadoPago);
    }

    private async Task<BillingEvent?> TranslateAuthorizedPaymentAsync(string id, CancellationToken ct)
    {
        var payment = await _client.GetAuthorizedPaymentAsync(id, ct)
            ?? throw new MercadoPagoApiException(404, $"Mercado Pago authorized payment {id} not found.");

        // "scheduled" = announced for later, "recycling" = MP will retry by itself: neither is an outcome yet.
        if (payment.Status.Equals("scheduled", StringComparison.OrdinalIgnoreCase) ||
            payment.Status.Equals("recycling", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var pre = await _client.GetPreapprovalAsync(payment.PreapprovalId, ct)
            ?? throw new MercadoPagoApiException(404, $"Mercado Pago preapproval {payment.PreapprovalId} not found.");
        var customerId = pre.PayerId ?? $"mp_payer_{pre.Id}";
        var eventId = $"mp:authpay:{payment.Id}:{Version(payment.LastModified)}";

        var approved = string.Equals(payment.PaymentStatus, "approved", StringComparison.OrdinalIgnoreCase);
        if (approved)
        {
            var (start, end) = Period(pre, anchor: payment.LastModified);
            return new PaymentSucceeded(eventId, payment.LastModified, customerId, pre.Id, start, end,
                ToMinorUnits(payment.Amount), payment.CurrencyId.ToLowerInvariant(), payment.PaymentId ?? payment.Id);
        }

        return new PaymentFailed(eventId, payment.LastModified, customerId, pre.Id, Math.Max(1, payment.RetryAttempt));
    }

    private async Task<BillingEvent?> TranslatePaymentAsync(string id, CancellationToken ct)
    {
        var payment = await _client.GetPaymentAsync(id, ct)
            ?? throw new MercadoPagoApiException(404, $"Mercado Pago payment {id} not found.");

        var refunded = payment.Status.Equals("refunded", StringComparison.OrdinalIgnoreCase) ||
                       payment.Status.Equals("charged_back", StringComparison.OrdinalIgnoreCase) ||
                       payment.AmountRefunded > 0;
        if (!refunded)
        {
            return null;
        }

        var refundedMinor = ToMinorUnits(payment.AmountRefunded > 0 ? payment.AmountRefunded : payment.Amount);
        return new ChargeRefunded(
            ProviderEventId: $"mp:payment:{payment.Id}:{refundedMinor}",
            OccurredAtUtc: payment.DateLastUpdated,
            CustomerId: payment.PayerId ?? string.Empty,
            ChargeId: payment.Id,
            InvoiceId: null,
            Amount: ToMinorUnits(payment.Amount),
            AmountRefunded: refundedMinor,
            Currency: payment.CurrencyId.ToLowerInvariant(),
            Reason: payment.StatusDetail);
    }

    /// <summary>MP gives the next charge date; the period ends there and started one interval before.</summary>
    private static (DateTime Start, DateTime End) Period(MpPreapproval pre, DateTime? anchor = null)
    {
        var months = pre.FrequencyType.Equals("years", StringComparison.OrdinalIgnoreCase) ? 12 * pre.Frequency : Math.Max(1, pre.Frequency);
        var end = pre.NextPaymentDate ?? (anchor ?? pre.LastModified).AddMonths(months);
        return (end.AddMonths(-months), end);
    }

    private static long Version(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private static long ToMinorUnits(decimal amount) => (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);
}
