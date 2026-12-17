using Application.Abstractions.Billing;
using Application.Abstractions.Data;
using Domain.Leads;
using Domain.Leads.Events;
using Domain.Notifications;
using MediatR;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.Notifications;

/// <summary>saas-v2 F4.2: a new lead, and a lead handed to a specific agent.</summary>
internal sealed class LeadNotificationHandler(
    IApplicationDbContext context,
    NotificationPublisher publisher,
    IDateTimeProvider clock)
    : INotificationHandler<LeadCreatedDomainEvent>,
      INotificationHandler<LeadAssignedDomainEvent>
{
    public async Task Handle(LeadCreatedDomainEvent notification, CancellationToken cancellationToken)
    {
        Lead? lead = await context.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == notification.LeadId, cancellationToken);
        if (lead is null)
        {
            return;
        }

        bool published = await publisher.PublishAsync(
            lead.DealerId,
            NotificationKinds.NewLead,
            "Nuevo lead",
            $"{lead.ClientName} consultó por la web o un canal conectado.",
            "/dashboard/leads",
            NotificationAudience.Everyone,
            null,
            $"lead-created:{lead.Id}",
            clock.UtcNow,
            cancellationToken);

        if (published)
        {
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task Handle(LeadAssignedDomainEvent notification, CancellationToken cancellationToken)
    {
        Lead? lead = await context.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == notification.LeadId, cancellationToken);
        if (lead is null)
        {
            return;
        }

        bool published = await publisher.PublishAsync(
            lead.DealerId,
            NotificationKinds.LeadAssigned,
            "Te asignaron un lead",
            lead.ClientName,
            "/dashboard/leads",
            NotificationAudience.User,
            notification.AgentId,
            $"lead-assigned:{lead.Id}:{notification.AgentId}",
            clock.UtcNow,
            cancellationToken);

        if (published)
        {
            await context.SaveChangesAsync(cancellationToken);
        }
    }
}

/// <summary>saas-v2 F4.2: billing notices for the dealer's administrators (failed payment, trial about to end).</summary>
internal sealed class BillingNotificationHandler(
    IApplicationDbContext context,
    NotificationPublisher publisher,
    IDateTimeProvider clock)
    : INotificationHandler<PaymentFailed>,
      INotificationHandler<TrialWillEnd>
{
    public async Task Handle(PaymentFailed notification, CancellationToken cancellationToken)
    {
        Guid? dealerId = await DealerOfAsync(notification.CustomerId, cancellationToken);
        if (dealerId is null)
        {
            return;
        }

        bool published = await publisher.PublishAsync(
            dealerId.Value,
            NotificationKinds.PaymentFailed,
            "No pudimos cobrar tu suscripción",
            "Actualizá tu medio de pago para evitar la interrupción del servicio.",
            "/dashboard/configuracion?tab=suscripcion",
            NotificationAudience.Admins,
            null,
            $"billing:{notification.ProviderEventId}",
            clock.UtcNow,
            cancellationToken);

        // No SaveChanges here: the billing job commits this together with the subscription state, so a failed
        // apply never leaves a notice (or a half-applied state) behind.
        _ = published;
    }

    public async Task Handle(TrialWillEnd notification, CancellationToken cancellationToken)
    {
        Guid? dealerId = await DealerOfAsync(notification.CustomerId, cancellationToken);
        if (dealerId is null)
        {
            return;
        }

        DateTime endsAt = notification.TrialEndsAtUtc ?? notification.OccurredAtUtc.AddDays(3);
        bool published = await publisher.PublishAsync(
            dealerId.Value,
            NotificationKinds.TrialEnding,
            "Tu período de prueba está por terminar",
            $"Termina el {endsAt:dd/MM/yyyy}. Revisá tu plan y medio de pago para no perder el acceso.",
            "/dashboard/configuracion?tab=suscripcion",
            NotificationAudience.Admins,
            null,
            $"billing:{notification.ProviderEventId}",
            clock.UtcNow,
            cancellationToken);

        // No SaveChanges here: the billing job commits this together with the subscription state, so a failed
        // apply never leaves a notice (or a half-applied state) behind.
        _ = published;
    }

    private async Task<Guid?> DealerOfAsync(string customerId, CancellationToken cancellationToken) =>
        await context.DealerSubscriptions
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(s => s.StripeCustomerId == customerId)
            .Select(s => (Guid?)s.DealerId)
            .FirstOrDefaultAsync(cancellationToken);
}
