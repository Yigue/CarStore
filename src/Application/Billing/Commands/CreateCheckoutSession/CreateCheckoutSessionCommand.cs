using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;
using Domain.Billing;
using System;

namespace Application.Billing.Commands.CreateCheckoutSession;

/// <summary>saas-v2 F1: <paramref name="PlanCode"/> null → the dealer's current plan (or the default one).</summary>
public sealed record CreateCheckoutSessionCommand(
    Guid DealerId,
    string Email,
    string? PlanCode = null,
    BillingInterval Interval = BillingInterval.Monthly,
    /// <summary>saas-v2 F2.3: payment provider of the new subscription (Mercado Pago for ARS dealers).</summary>
    BillingProvider Provider = BillingProvider.Stripe) : ICommand<CheckoutSessionResponse>;

public sealed record CheckoutSessionResponse(string Url);
