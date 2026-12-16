using SharedKernel;

namespace Domain.Billing;

public static class DealerSubscriptionErrors
{
    public static readonly Error InvalidTransition = Error.Problem(
        "DealerSubscription.InvalidTransition",
        "The requested subscription status transition is invalid.");

    public static readonly Error DuplicateForDealer = Error.Conflict(
        "DealerSubscription.DuplicateForDealer",
        "A subscription already exists for this dealer.");

    public static readonly Error TerminalCancelled = Error.Problem(
        "DealerSubscription.TerminalCancelled",
        "The subscription is cancelled and cannot be modified.");

    /// <summary>spr PR 1.1 (ADR B1): provisioning rejects a plan code that is not in <c>IPlanCatalog</c>.</summary>
    public static readonly Error UnknownPlanCode = Error.Validation(
        "DealerSubscription.UnknownPlanCode",
        "The requested plan code is not sellable.");

    /// <summary>saas-v2 F1: a plan change needs a live provider subscription (Active or Trialing).</summary>
    public static readonly Error NoChangeableSubscription = Error.Conflict(
        "DealerSubscription.NoChangeableSubscription",
        "No hay una suscripción activa para cambiar de plan. Suscribite primero desde el checkout.");

    /// <summary>saas-v2 F1 (D2): the plan exists but is not sold with the requested billing interval.</summary>
    public static readonly Error IntervalUnavailable = Error.Validation(
        "DealerSubscription.IntervalUnavailable",
        "Ese plan no se vende con el intervalo de facturación pedido.");
}
