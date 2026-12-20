using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Application.Abstractions.Fiscal;
using Domain.Billing;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Billing.Fiscal;

/// <summary>
/// saas-v2 F2.5: an accepted <see cref="PaymentSucceeded"/> asks for one fiscal invoice. Only the request is recorded
/// (Pending) inside the webhook unit of work; the provider is called later by <see cref="IssuePendingFiscalDocumentsCommand"/>,
/// so a fiscal outage can never fail or delay payment processing. Replays are ignored via the source key.
/// </summary>
internal sealed class RequestFiscalInvoiceOnPaymentHandler : INotificationHandler<PaymentSucceeded>
{
    private readonly IApplicationDbContext _context;
    private readonly IFiscalInvoiceIssuer _issuer;
    private readonly TimeProvider _clock;
    private readonly ILogger<RequestFiscalInvoiceOnPaymentHandler> _logger;

    public RequestFiscalInvoiceOnPaymentHandler(
        IApplicationDbContext context,
        IFiscalInvoiceIssuer issuer,
        TimeProvider clock,
        ILogger<RequestFiscalInvoiceOnPaymentHandler> logger)
    {
        _context = context;
        _issuer = issuer;
        _clock = clock;
        _logger = logger;
    }

    public async Task Handle(PaymentSucceeded notification, CancellationToken cancellationToken)
    {
        if (!_issuer.IsEnabled)
        {
            return;
        }

        if (notification.AmountMinor <= 0 || string.IsNullOrWhiteSpace(notification.PaymentReference))
        {
            // A $0 invoice (trial, 100% coupon) or an event without a payment reference has nothing to invoice.
            _logger.LogInformation("Payment event {EventId} carries no billable amount/reference; no fiscal invoice requested.",
                notification.ProviderEventId);
            return;
        }

        DealerSubscription? subscription = await _context.DealerSubscriptions
            .FirstOrDefaultAsync(s => s.StripeCustomerId == notification.CustomerId, cancellationToken);
        if (subscription is null)
        {
            _logger.LogWarning("Payment event {EventId}: no subscription for provider customer; no fiscal invoice requested.",
                notification.ProviderEventId);
            return;
        }

        var sourceKey = $"invoice:{notification.PaymentReference}";
        bool exists = await _context.FiscalInvoices.AnyAsync(i => i.SourceKey == sourceKey, cancellationToken)
            || _context.FiscalInvoices.Local.Any(i => i.SourceKey == sourceKey);
        if (exists)
        {
            return;
        }

        _context.FiscalInvoices.Add(FiscalInvoice.RequestInvoice(
            subscription.DealerId,
            subscription.Id,
            subscription.Provider,
            notification.PaymentReference,
            notification.AmountMinor,
            notification.Currency,
            $"Suscripción CarStore - plan {subscription.PlanCode}",
            _clock.GetUtcNow().UtcDateTime));
    }
}

/// <summary>
/// saas-v2 F2.6: a refund of a payment that has an invoice asks for a credit note for the refunded delta. The refund
/// event reports the cumulative refunded amount, so earlier credit notes for the same invoice are subtracted: two
/// partial refunds yield two credit notes that add up, never one that double-counts.
/// </summary>
internal sealed class RequestCreditNoteOnRefundHandler : INotificationHandler<ChargeRefunded>
{
    private readonly IApplicationDbContext _context;
    private readonly IFiscalInvoiceIssuer _issuer;
    private readonly TimeProvider _clock;
    private readonly ILogger<RequestCreditNoteOnRefundHandler> _logger;

    public RequestCreditNoteOnRefundHandler(
        IApplicationDbContext context,
        IFiscalInvoiceIssuer issuer,
        TimeProvider clock,
        ILogger<RequestCreditNoteOnRefundHandler> logger)
    {
        _context = context;
        _issuer = issuer;
        _clock = clock;
        _logger = logger;
    }

    public async Task Handle(ChargeRefunded notification, CancellationToken cancellationToken)
    {
        if (!_issuer.IsEnabled)
        {
            return;
        }

        var sourceKey = $"credit-note:{notification.ProviderEventId}";
        bool exists = await _context.FiscalInvoices.AnyAsync(i => i.SourceKey == sourceKey, cancellationToken)
            || _context.FiscalInvoices.Local.Any(i => i.SourceKey == sourceKey);
        if (exists)
        {
            return;
        }

        string? invoiceRef = notification.InvoiceId;
        string chargeRef = notification.ChargeId;
        FiscalInvoice? original = await _context.FiscalInvoices
            
            .Where(i => i.Kind == FiscalDocumentKind.Invoice
                        && (i.PaymentReference == chargeRef || (invoiceRef != null && i.PaymentReference == invoiceRef)))
            .FirstOrDefaultAsync(cancellationToken);

        if (original is null)
        {
            _logger.LogInformation("Refund event {EventId}: no fiscal invoice for the payment; no credit note requested.",
                notification.ProviderEventId);
            return;
        }

        long alreadyCredited = await _context.FiscalInvoices
            
            .Where(i => i.RelatedInvoiceId == original.Id)
            .SumAsync(i => i.AmountMinor, cancellationToken);

        // Never credit more than the invoice, and never twice for the same money.
        long delta = Math.Min(notification.AmountRefunded, original.AmountMinor) - alreadyCredited;
        if (delta <= 0)
        {
            return;
        }

        _context.FiscalInvoices.Add(FiscalInvoice.RequestCreditNote(
            original.DealerId,
            original.SubscriptionId,
            original.Provider,
            notification.ProviderEventId,
            original,
            delta,
            original.Currency,
            $"Nota de crédito - {original.Description}",
            _clock.GetUtcNow().UtcDateTime));
    }
}
