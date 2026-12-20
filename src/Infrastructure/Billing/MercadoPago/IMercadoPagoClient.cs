using System;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2: the only door to the Mercado Pago REST API. Everything above it (gateway, translator, jobs)
/// depends on this interface, so tests run the whole flow against <c>SimulatedMercadoPagoClient</c> with no
/// network and no credentials. Read methods return null on 404; any other failure throws
/// <see cref="MercadoPagoApiException"/> (transient ones are retried inside the implementation first).
/// </summary>
public interface IMercadoPagoClient
{
    Task<MpPreapproval?> GetPreapprovalAsync(string id, CancellationToken ct = default);

    Task<MpAuthorizedPayment?> GetAuthorizedPaymentAsync(string id, CancellationToken ct = default);

    Task<MpPayment?> GetPaymentAsync(string id, CancellationToken ct = default);

    Task<MpPreapproval> CreatePreapprovalAsync(MpCreatePreapproval request, string idempotencyKey, CancellationToken ct = default);

    /// <summary>Sets <c>status</c> (<c>cancelled</c>, <c>paused</c>, <c>authorized</c>) and/or the recurring amount.</summary>
    Task<MpPreapproval> UpdatePreapprovalAsync(string id, MpUpdatePreapproval request, CancellationToken ct = default);

    /// <summary>First live preapproval whose <c>external_reference</c> starts with the given prefix, or null.</summary>
    Task<MpPreapproval?> FindPreapprovalByExternalReferenceAsync(string externalReference, CancellationToken ct = default);

    /// <summary>Full or partial refund of an approved payment. <paramref name="amount"/> null → full.</summary>
    Task<MpRefund> RefundPaymentAsync(string paymentId, decimal? amount, string idempotencyKey, CancellationToken ct = default);
}

public sealed record MpPreapproval(
    string Id,
    string Status,
    string? PayerId,
    string? PayerEmail,
    string? ExternalReference,
    string? Reason,
    decimal Amount,
    string CurrencyId,
    int Frequency,
    string FrequencyType,
    DateTime? NextPaymentDate,
    DateTime? StartDate,
    DateTime? FreeTrialEnd,
    DateTime DateCreated,
    DateTime LastModified,
    string? InitPoint);

public sealed record MpAuthorizedPayment(
    string Id,
    string PreapprovalId,
    string Status,
    string? PaymentStatus,
    string? PaymentId,
    decimal Amount,
    string CurrencyId,
    int RetryAttempt,
    DateTime DateCreated,
    DateTime LastModified);

public sealed record MpPayment(
    string Id,
    string Status,
    string? StatusDetail,
    decimal Amount,
    decimal AmountRefunded,
    string CurrencyId,
    string? PayerId,
    string? PreapprovalId,
    string? ExternalReference,
    DateTime DateLastUpdated);

public sealed record MpRefund(string Id, string PaymentId, decimal Amount, string Status);

public sealed record MpCreatePreapproval(
    string Reason,
    string ExternalReference,
    string PayerEmail,
    decimal Amount,
    string CurrencyId,
    int Frequency,
    string FrequencyType,
    int? FreeTrialDays,
    string BackUrl,
    string? NotificationUrl);

public sealed record MpUpdatePreapproval(string? Status = null, decimal? Amount = null, string? CurrencyId = null);

/// <summary>Non-success answer from Mercado Pago. <see cref="IsTransient"/> tells callers whether a retry can help.</summary>
public sealed class MercadoPagoApiException : Exception
{
    public MercadoPagoApiException(int statusCode, string message, Exception? inner = null) : base(message, inner)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }

    public bool IsTransient => StatusCode is 0 or 408 or 429 or >= 500;
}
