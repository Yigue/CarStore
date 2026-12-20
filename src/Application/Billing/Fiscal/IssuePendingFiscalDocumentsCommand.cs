using Application.Abstractions.Data;
using Application.Abstractions.Fiscal;
using Application.Abstractions.Messaging;
using Application.Billing.EventHandlers;
using Domain.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SharedKernel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DealerSettingsEntity = Domain.DealerSettings.DealerSettings;

namespace Application.Billing.Fiscal;

/// <summary>saas-v2 F2.5: one pass over the documents that are due. Run by the fiscal job every minute.</summary>
public sealed record IssuePendingFiscalDocumentsCommand(int BatchSize = 20) : ICommand<IssuePendingFiscalDocumentsResult>;

public sealed record IssuePendingFiscalDocumentsResult(int Issued, int Retrying, int Failed, int Deferred);

internal sealed class IssuePendingFiscalDocumentsCommandHandler
    : ICommandHandler<IssuePendingFiscalDocumentsCommand, IssuePendingFiscalDocumentsResult>
{
    private readonly IApplicationDbContext _context;
    private readonly IFiscalInvoiceIssuer _issuer;
    private readonly IEmailService _emailService;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;
    private readonly ILogger<IssuePendingFiscalDocumentsCommandHandler> _logger;

    public IssuePendingFiscalDocumentsCommandHandler(
        IApplicationDbContext context,
        IFiscalInvoiceIssuer issuer,
        IEmailService emailService,
        IConfiguration configuration,
        TimeProvider clock,
        ILogger<IssuePendingFiscalDocumentsCommandHandler> logger)
    {
        _context = context;
        _issuer = issuer;
        _emailService = emailService;
        _configuration = configuration;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<IssuePendingFiscalDocumentsResult>> Handle(
        IssuePendingFiscalDocumentsCommand request, CancellationToken cancellationToken)
    {
        if (!_issuer.IsEnabled)
        {
            return Result.Success(new IssuePendingFiscalDocumentsResult(0, 0, 0, 0));
        }

        DateTime now = _clock.GetUtcNow().UtcDateTime;
        int batch = Math.Clamp(request.BatchSize, 1, 200);

        // Invoices first: a credit note can only be issued once the invoice it cancels exists.
        List<FiscalInvoice> due = await _context.FiscalInvoices
            .Where(i => i.Status == FiscalDocumentStatus.Pending && (i.NextAttemptAtUtc == null || i.NextAttemptAtUtc <= now))
            .OrderBy(i => i.Kind)
            .ThenBy(i => i.CreatedAtUtc)
            .Take(batch)
            .ToListAsync(cancellationToken);

        int issued = 0, retrying = 0, failed = 0, deferred = 0;
        var issuedHere = new List<FiscalInvoice>();

        foreach (FiscalInvoice document in due)
        {
            string? relatedNumber = null;
            if (document.Kind == FiscalDocumentKind.CreditNote)
            {
                FiscalInvoice? original = due.FirstOrDefault(d => d.Id == document.RelatedInvoiceId)
                    ?? await _context.FiscalInvoices.FirstOrDefaultAsync(i => i.Id == document.RelatedInvoiceId, cancellationToken);
                if (original is null || original.Status == FiscalDocumentStatus.Failed)
                {
                    document.RegisterFailure("La factura original no se pudo emitir.", transient: false, now);
                    failed++;
                    await _context.SaveChangesAsync(cancellationToken);
                    continue;
                }

                if (original.Status != FiscalDocumentStatus.Issued)
                {
                    deferred++; // wait for the invoice (still pending/retrying) — no attempt consumed
                    continue;
                }

                relatedNumber = original.Number;
            }

            try
            {
                FiscalIssueResult result = await _issuer.IssueAsync(new FiscalIssueRequest(
                    document.SourceKey,
                    document.Kind,
                    document.DealerId,
                    document.AmountMinor,
                    document.Currency,
                    document.Description,
                    now,
                    relatedNumber), cancellationToken);

                document.MarkIssued(result.Cae, result.CaeDueDate, result.PointOfSale, result.Number, result.DocumentType, now);
                issued++;
                issuedHere.Add(document);
            }
            catch (FiscalIssuanceException ex)
            {
                document.RegisterFailure(ex.Message, ex.IsTransient, now);
                if (document.Status == FiscalDocumentStatus.Failed)
                {
                    failed++;
                    _logger.LogError(ex, "Fiscal document {DocumentId} ({Kind}) failed permanently after {Attempts} attempt(s).",
                        document.Id, document.Kind, document.Attempts);
                }
                else
                {
                    retrying++;
                    _logger.LogWarning(ex, "Fiscal document {DocumentId} ({Kind}) will be retried at {NextAttempt:o}.",
                        document.Id, document.Kind, document.NextAttemptAtUtc);
                }
            }

            // Persist each outcome right away: a crash later in the batch must not lose an issued CAE (the issuer is
            // idempotent on the key, so a re-run after a lost save returns the same document rather than a new one).
            await _context.SaveChangesAsync(cancellationToken);
        }

        foreach (FiscalInvoice document in issuedHere)
        {
            await NotifyAsync(document, cancellationToken);
        }

        return Result.Success(new IssuePendingFiscalDocumentsResult(issued, retrying, failed, deferred));
    }

    private async Task NotifyAsync(FiscalInvoice document, CancellationToken ct)
    {
        try
        {
            DealerSettingsEntity? settings = await _context.DealerSettings
                .FirstOrDefaultAsync(d => d.DealerId == document.DealerId, ct);
            IReadOnlyList<BillingRecipient> recipients =
                await BillingNotificationSupport.ResolveRecipientsAsync(_context, document.DealerId, settings, ct);

            string baseUrl = (_configuration["Frontend:BaseUrl"] ?? "http://localhost:3000").TrimEnd('/');
            string kind = document.Kind == FiscalDocumentKind.CreditNote ? "nota de crédito" : "factura";
            string amount = BillingNotificationSupport.HtmlEncode(BillingNotificationSupport.FormatMoney(document.AmountMinor, document.Currency));
            string number = BillingNotificationSupport.HtmlEncode(document.Number ?? string.Empty);
            string link = $"{baseUrl}/dashboard/configuracion";

            // The email transport has no attachments (same constraint as quotes): the PDF is downloaded from the app.
            await BillingNotificationSupport.SendAsync(
                _emailService, _logger, recipients,
                $"Tu {kind} de CarStore {document.Number}",
                r => $"{BillingNotificationSupport.Greeting(r)}\n\n" +
                     $"Emitimos la {kind} {number} por {amount} correspondiente a tu suscripción.\n\n" +
                     $"Podés descargar el PDF desde Configuración → Suscripción: {BillingNotificationSupport.HtmlEncode(link)}\n\n" +
                     "Equipo CarStore",
                ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The document is issued and saved; a notification problem must never undo or re-run it.
            _logger.LogError(ex, "Could not notify the dealer about fiscal document {DocumentId}.", document.Id);
        }
    }
}
