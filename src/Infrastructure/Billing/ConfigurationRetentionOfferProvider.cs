using Application.Abstractions.Billing;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Billing;

/// <summary>saas-v2 F4.3: reads the retention offer from <c>Billing:Retention:*</c>. Both values are required.</summary>
internal sealed class ConfigurationRetentionOfferProvider(IConfiguration configuration) : IRetentionOfferProvider
{
    public RetentionOffer? Current
    {
        get
        {
            string? couponId = configuration["Billing:Retention:CouponId"];
            string? description = configuration["Billing:Retention:Description"];
            return string.IsNullOrWhiteSpace(couponId) || string.IsNullOrWhiteSpace(description)
                ? null
                : new RetentionOffer(couponId.Trim(), description.Trim());
        }
    }
}
