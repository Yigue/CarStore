namespace Application.Abstractions.Billing;

/// <summary>
/// saas-v2 F4.3: the offer shown before a dealer cancels (e.g. "50% off for 3 months"). Configured by
/// the operator (<c>Billing:Retention:CouponId</c> + <c>Billing:Retention:Description</c>); null when
/// none is configured, in which case the flow goes straight to the cancellation.
/// </summary>
public interface IRetentionOfferProvider
{
    RetentionOffer? Current { get; }
}

/// <param name="CouponId">Provider coupon applied to the subscription when the dealer accepts.</param>
/// <param name="Description">Text shown to the dealer, in Spanish.</param>
public sealed record RetentionOffer(string CouponId, string Description);
