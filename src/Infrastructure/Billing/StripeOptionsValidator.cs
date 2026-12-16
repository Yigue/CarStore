using Microsoft.Extensions.Options;

namespace Infrastructure.Billing;

/// <summary>
/// Fails fast on startup instead of silently selling the wrong price. saas-v2 F1 lifts the "plan único"
/// invariant (ADR B1): one or more plans, each with a monthly price; when <see cref="StripeOptions.Plans"/>
/// is configured, <see cref="StripeOptions.DefaultPlanCode"/> must name one of them, and no Stripe price
/// may be shared by two plans/intervals (the webhook maps a price back to exactly one plan).
/// </summary>
public sealed class StripeOptionsValidator : IValidateOptions<StripeOptions>
{
    public ValidateOptionsResult Validate(string? name, StripeOptions options)
    {
        var plans = options.ResolvePlans();
        var failures = new List<string>();

        if (plans.Count == 0)
        {
            failures.Add("Stripe must expose at least one sellable plan (set Stripe:PriceId or Stripe:Plans).");
        }

        if (options.Plans.Count > 0 && !options.Plans.ContainsKey(options.DefaultPlanCode))
        {
            failures.Add($"Stripe:DefaultPlanCode '{options.DefaultPlanCode}' is not one of the configured Stripe:Plans.");
        }

        var seenPrices = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (code, plan) in plans)
        {
            if (string.IsNullOrWhiteSpace(plan.PriceId))
            {
                failures.Add($"Stripe:Plans:{code}:PriceId is required.");
            }
            else if (!seenPrices.Add(plan.PriceId))
            {
                failures.Add($"Stripe price '{plan.PriceId}' is used by more than one plan/interval.");
            }

            if (!string.IsNullOrWhiteSpace(plan.AnnualPriceId) && !seenPrices.Add(plan.AnnualPriceId))
            {
                failures.Add($"Stripe price '{plan.AnnualPriceId}' is used by more than one plan/interval.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
