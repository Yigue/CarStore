using FluentAssertions;
using Infrastructure.Billing;
using Xunit;

namespace ApplicationTests.Billing;

/// <summary>
/// spr PR 1.1 (ADR B1) introduced the validator with "plan único"; saas-v2 F1 lifts it: one or more plans,
/// the default plan must be one of them, and no Stripe price can belong to two plans/intervals.
/// </summary>
public class StripeOptionsValidatorTests
{
    private readonly StripeOptionsValidator _validator = new();

    private static StripeOptions ThreePlans() => new()
    {
        SecretKey = "sk_test",
        WebhookSecret = "whsec_test",
        PriceId = "price_legacy",
        DefaultPlanCode = "profesional",
        Plans =
        {
            ["basico"] = new StripePlanOptions { PriceId = "price_basico_m", AnnualPriceId = "price_basico_y" },
            ["profesional"] = new StripePlanOptions { PriceId = "price_pro_m", AnnualPriceId = "price_pro_y" },
            ["empresa"] = new StripePlanOptions { PriceId = "price_emp_m" }
        }
    };

    [Fact]
    public void SeveralPlans_WithDefaultAmongThem_Succeeds()
    {
        var result = _validator.Validate(null, ThreePlans());

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void DefaultPlanCode_NotAmongConfiguredPlans_FailsValidation()
    {
        var options = ThreePlans();
        options.DefaultPlanCode = "standard";

        var result = _validator.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("DefaultPlanCode");
    }

    [Fact]
    public void SamePriceOnTwoPlans_FailsValidation()
    {
        var options = ThreePlans();
        options.Plans["empresa"].AnnualPriceId = "price_pro_m";

        var result = _validator.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("price_pro_m");
    }

    [Fact]
    public void PlanWithoutMonthlyPrice_FailsValidation()
    {
        var options = ThreePlans();
        options.Plans["basico"].PriceId = string.Empty;

        var result = _validator.Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("basico");
    }

    [Fact]
    public void ExactlyOneSellablePlan_ViaPlansDictionary_Succeeds()
    {
        var options = new StripeOptions
        {
            SecretKey = "sk_test",
            WebhookSecret = "whsec_test",
            PriceId = "price_legacy",
            Plans =
            {
                ["standard"] = new StripePlanOptions { PriceId = "price_standard" }
            }
        };

        var result = _validator.Validate(null, options);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void ExactlyOneSellablePlan_SynthesizedFromLegacyPriceId_Succeeds()
    {
        var options = new StripeOptions
        {
            SecretKey = "sk_test",
            WebhookSecret = "whsec_test",
            PriceId = "price_legacy"
        };

        var result = _validator.Validate(null, options);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void NoSellablePlan_FailsValidation()
    {
        var options = new StripeOptions
        {
            SecretKey = "sk_test",
            WebhookSecret = "whsec_test",
            PriceId = string.Empty
        };

        var result = _validator.Validate(null, options);

        result.Failed.Should().BeTrue();
    }
}
