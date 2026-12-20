using Application.Abstractions.Data;
using Application.Billing.ApplyBillingEvent;
using Domain.Shared;
using Infrastructure.Billing;
using Infrastructure.Billing.MercadoPago;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Quartz;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Infrastructure.BackgroundJobs;

/// <summary>
/// saas-v2 F2.2: drains <c>MercadoPagoRaw</c> outbox rows. Per message: translate (one authenticated read of
/// the resource from MP) → idempotency guard → <see cref="ApplyBillingEventCommand"/>. Failure policy:
/// a transient MP error (5xx/429/404-ahead-of-consistency) leaves the row unprocessed so the next tick retries,
/// for up to <see cref="RetryWindow"/>; anything else (bad payload, domain error) is parked with its error so
/// one poison message never blocks the queue, and the tracked changes of the failed unit are discarded.
/// </summary>
[DisallowConcurrentExecution]
public sealed class ProcessMercadoPagoWebhooksJob : IJob
{
    private static readonly TimeSpan RetryWindow = TimeSpan.FromHours(1);

    private readonly IApplicationDbContext _dbContext;
    private readonly MercadoPagoBillingEventTranslator _translator;
    private readonly ProcessedStripeEventRepository _processedEvents;
    private readonly ISender _sender;
    private readonly ILogger<ProcessMercadoPagoWebhooksJob> _logger;

    public ProcessMercadoPagoWebhooksJob(
        IApplicationDbContext dbContext,
        MercadoPagoBillingEventTranslator translator,
        ProcessedStripeEventRepository processedEvents,
        ISender sender,
        ILogger<ProcessMercadoPagoWebhooksJob> logger)
    {
        _dbContext = dbContext;
        _translator = translator;
        _processedEvents = processedEvents;
        _sender = sender;
        _logger = logger;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        var messages = await _dbContext.OutboxMessages
            .Where(m => m.Type == MercadoPagoWebhookEndpoint.OutboxType && m.ProcessedOnUtc == null)
            .OrderBy(m => m.OccurredOnUtc)
            .Take(20)
            .ToListAsync(ct);

        foreach (var message in messages)
        {
            try
            {
                var notification = JsonSerializer.Deserialize<MercadoPagoNotification>(message.Content)
                    ?? throw new JsonException("Empty Mercado Pago envelope.");

                var billingEvent = await _translator.TranslateAsync(notification, ct);
                if (billingEvent is not null)
                {
                    if (await _processedEvents.TryAddAsync(billingEvent.ProviderEventId, null, ct))
                    {
                        var result = await _sender.Send(new ApplyBillingEventCommand(billingEvent), ct);
                        if (result.IsFailure)
                        {
                            throw new InvalidOperationException($"ApplyBillingEvent failed: {result.Error.Description}");
                        }

                        _logger.LogInformation("Processed Mercado Pago event {EventId} ({Type}).", billingEvent.ProviderEventId, billingEvent.GetType().Name);
                    }
                    else
                    {
                        _logger.LogInformation("Duplicate Mercado Pago event {EventId} ignored.", billingEvent.ProviderEventId);
                    }
                }

                message.ProcessedOnUtc = DateTime.UtcNow;
            }
            catch (MercadoPagoApiException ex) when (ex.IsTransient || ex.StatusCode == 404)
            {
                if (DateTime.UtcNow - message.OccurredOnUtc < RetryWindow)
                {
                    _logger.LogWarning(ex, "Transient Mercado Pago failure on message {MessageId}; will retry.", message.Id);
                    DiscardTrackedChangesExceptOutbox();
                    continue;
                }

                Park(message, ex);
            }
            catch (Exception ex)
            {
                Park(message, ex);
            }

            await _dbContext.SaveChangesAsync(ct);
        }
    }

    private void Park(OutboxMessage message, Exception ex)
    {
        _logger.LogError(ex, "Failed to process Mercado Pago message {MessageId}; parked.", message.Id);
        // Fail closed: drop the idempotency row / subscription state of this unit so a redelivery is applied.
        DiscardTrackedChangesExceptOutbox();
        message.ProcessedOnUtc = DateTime.UtcNow;
        message.Error = ex.ToString();
    }

    private void DiscardTrackedChangesExceptOutbox()
    {
        if (_dbContext is not DbContext ef)
        {
            throw new InvalidOperationException("ProcessMercadoPagoWebhooksJob requires an EF Core DbContext.");
        }

        foreach (var entry in ef.ChangeTracker.Entries().Where(e => e.Entity is not OutboxMessage).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }
}
