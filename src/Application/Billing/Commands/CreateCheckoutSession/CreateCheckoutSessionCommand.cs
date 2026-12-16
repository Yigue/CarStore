using Application.Abstractions.Billing;
using Application.Abstractions.Messaging;
using System;

namespace Application.Billing.Commands.CreateCheckoutSession;

/// <summary>saas-v2 F1: <paramref name="PlanCode"/> null → the dealer's current plan (or the default one).</summary>
public sealed record CreateCheckoutSessionCommand(
    Guid DealerId,
    string Email,
    string? PlanCode = null,
    BillingInterval Interval = BillingInterval.Monthly) : ICommand<CheckoutSessionResponse>;

public sealed record CheckoutSessionResponse(string Url);
