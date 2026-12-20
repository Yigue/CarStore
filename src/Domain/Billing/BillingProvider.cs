namespace Domain.Billing;

/// <summary>
/// saas-v2 F2.3: the payment provider that owns a dealer's subscription. Stripe is the original (and
/// default, so every pre-existing row stays valid); MercadoPago serves ARS dealers. The provider-side ids
/// are stored in the same columns for both (<see cref="DealerSubscription.StripeCustomerId"/> /
/// <see cref="DealerSubscription.StripeSubscriptionId"/>) — their names are historical, the column pair is
/// "provider customer id / provider subscription id".
/// </summary>
public enum BillingProvider
{
    Stripe = 0,
    MercadoPago = 1
}
