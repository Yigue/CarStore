using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Infrastructure.Billing.MercadoPago;

/// <summary>
/// saas-v2 F2.2/F2.9: in-memory Mercado Pago. It backs the automated tests and the credential-less demo mode
/// (<c>MercadoPago:UseSimulator=true</c>, refused in Production) with the same observable behaviour the
/// gateway/translator rely on: preapprovals move pending → authorized/paused/cancelled, charges are
/// authorized payments with a payment status, refunds update the payment. Helper methods (<see cref="Authorize"/>,
/// <see cref="AddCharge"/>, …) play the part of the payer/MP; nothing here talks to the network.
/// </summary>
public sealed class SimulatedMercadoPagoClient : IMercadoPagoClient
{
    private readonly ConcurrentDictionary<string, MpPreapproval> _preapprovals = new();
    private readonly ConcurrentDictionary<string, MpAuthorizedPayment> _authorized = new();
    private readonly ConcurrentDictionary<string, MpPayment> _payments = new();
    private readonly ConcurrentDictionary<string, string> _idempotent = new();
    private readonly Func<DateTime> _now;
    private int _sequence;

    public SimulatedMercadoPagoClient(Func<DateTime>? now = null)
    {
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Number of write calls received (lets tests assert idempotency).</summary>
    public int WriteCalls { get; private set; }

    public IReadOnlyCollection<MpPreapproval> Preapprovals => _preapprovals.Values.ToArray();

    public Task<MpPreapproval?> GetPreapprovalAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_preapprovals.GetValueOrDefault(id));

    public Task<MpAuthorizedPayment?> GetAuthorizedPaymentAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_authorized.GetValueOrDefault(id));

    public Task<MpPayment?> GetPaymentAsync(string id, CancellationToken ct = default) =>
        Task.FromResult(_payments.GetValueOrDefault(id));

    public Task<MpPreapproval> CreatePreapprovalAsync(MpCreatePreapproval request, string idempotencyKey, CancellationToken ct = default)
    {
        WriteCalls++;
        // A retried POST with the same key returns the original resource, exactly like the real API.
        if (_idempotent.TryGetValue(idempotencyKey, out var existingId))
        {
            return Task.FromResult(_preapprovals[existingId]);
        }

        var id = $"sim{Interlocked.Increment(ref _sequence):D8}{Guid.NewGuid():N}"[..32];
        var now = _now();
        var pre = new MpPreapproval(
            id, "pending", PayerId: null, request.PayerEmail, request.ExternalReference, request.Reason,
            request.Amount, request.CurrencyId, request.Frequency, request.FrequencyType,
            NextPaymentDate: null, StartDate: now, FreeTrialEnd: null, DateCreated: now, LastModified: now,
            InitPoint: $"https://sandbox.mercadopago.local/checkout/{id}");
        _preapprovals[id] = pre;
        _idempotent[idempotencyKey] = id;
        return Task.FromResult(pre);
    }

    public Task<MpPreapproval> UpdatePreapprovalAsync(string id, MpUpdatePreapproval request, CancellationToken ct = default)
    {
        WriteCalls++;
        var pre = _preapprovals.GetValueOrDefault(id)
            ?? throw new MercadoPagoApiException(404, $"Preapproval {id} not found.");
        var updated = pre with
        {
            Status = request.Status ?? pre.Status,
            Amount = request.Amount ?? pre.Amount,
            LastModified = Next(pre.LastModified)
        };
        _preapprovals[id] = updated;
        return Task.FromResult(updated);
    }

    public Task<MpPreapproval?> FindPreapprovalByExternalReferenceAsync(string externalReference, CancellationToken ct = default)
    {
        var found = _preapprovals.Values
            .Where(p => p.ExternalReference == externalReference && !p.Status.Equals("cancelled", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.LastModified)
            .FirstOrDefault();
        return Task.FromResult(found);
    }

    public Task<MpRefund> RefundPaymentAsync(string paymentId, decimal? amount, string idempotencyKey, CancellationToken ct = default)
    {
        WriteCalls++;
        var payment = _payments.GetValueOrDefault(paymentId)
            ?? throw new MercadoPagoApiException(404, $"Payment {paymentId} not found.");
        var refund = amount ?? (payment.Amount - payment.AmountRefunded);
        var total = payment.AmountRefunded + refund;
        _payments[paymentId] = payment with
        {
            AmountRefunded = total,
            Status = total >= payment.Amount ? "refunded" : payment.Status,
            DateLastUpdated = Next(payment.DateLastUpdated)
        };
        return Task.FromResult(new MpRefund($"ref{paymentId}", paymentId, refund, "approved"));
    }

    // ----- payer / MP side, used by tests and the demo mode -----

    /// <summary>The payer approves the checkout: pending → authorized, with a payer id and the next charge date.</summary>
    public MpPreapproval Authorize(string id, string payerId = "100200300")
    {
        var pre = _preapprovals[id];
        var now = _now();
        var authorized = pre with
        {
            Status = "authorized",
            PayerId = payerId,
            NextPaymentDate = now.AddMonths(pre.FrequencyType == "years" ? 12 * pre.Frequency : pre.Frequency),
            LastModified = Next(pre.LastModified)
        };
        _preapprovals[id] = authorized;
        return authorized;
    }

    public MpPreapproval SetStatus(string id, string status)
    {
        var pre = _preapprovals[id];
        var updated = pre with { Status = status, LastModified = Next(pre.LastModified) };
        _preapprovals[id] = updated;
        return updated;
    }

    /// <summary>A recurring charge. <paramref name="paymentStatus"/>: approved, rejected, …</summary>
    public MpAuthorizedPayment AddCharge(string preapprovalId, string paymentStatus = "approved", int retryAttempt = 0, string status = "processed")
    {
        var pre = _preapprovals[preapprovalId];
        var n = Interlocked.Increment(ref _sequence);
        var paymentId = $"9{n:D9}";
        var now = Next(pre.LastModified);
        var authorized = new MpAuthorizedPayment($"ap{n:D9}", preapprovalId, status, paymentStatus, paymentId,
            pre.Amount, pre.CurrencyId, retryAttempt, now, now);
        _authorized[authorized.Id] = authorized;
        _payments[paymentId] = new MpPayment(paymentId, paymentStatus, null, pre.Amount, 0m, pre.CurrencyId,
            pre.PayerId, preapprovalId, pre.ExternalReference, now);
        return authorized;
    }

    public MpPayment? Payment(string id) => _payments.GetValueOrDefault(id);

    private DateTime Next(DateTime previous)
    {
        var now = _now();
        // Strictly increasing timestamps keep "newer state" semantics even when the clock is frozen in tests.
        return now > previous.AddMilliseconds(1) ? now : previous.AddMilliseconds(5);
    }
}
