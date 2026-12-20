using FluentAssertions;
using Infrastructure.Billing.MercadoPago;
using Xunit;

namespace InfrastructureTests.Billing.MercadoPago;

public class MercadoPagoOptionsValidatorTests
{
    private static MercadoPagoOptions Valid() => new()
    {
        AccessToken = "APP_USR-x",
        WebhookSecret = "s",
        Plans = { ["standard"] = new MercadoPagoPlanOptions { MonthlyAmount = 100m } }
    };

    private static Microsoft.Extensions.Options.ValidateOptionsResult Run(MercadoPagoOptions o) =>
        new MercadoPagoOptionsValidator().Validate(null, o);

    [Fact]
    public void DisabledByDefault_AndNeverFailsStartup() => Run(new MercadoPagoOptions()).Succeeded.Should().BeTrue();

    [Fact]
    public void CompleteConfiguration_Passes() => Run(Valid()).Succeeded.Should().BeTrue();

    [Fact]
    public void EnabledWithoutWebhookSecret_Fails()
    {
        var o = Valid();
        o.WebhookSecret = "";
        Run(o).Failures.Should().ContainSingle(f => f.Contains("WebhookSecret"));
    }

    [Fact]
    public void EnabledWithoutPlans_Fails()
    {
        var o = Valid();
        o.Plans.Clear();
        Run(o).Failed.Should().BeTrue();
    }

    [Fact]
    public void NonPositivePrices_Fail()
    {
        var o = Valid();
        o.Plans["standard"].MonthlyAmount = 0;
        o.Plans["standard"].AnnualAmount = -1;
        Run(o).Failures.Should().HaveCount(2);
    }

    [Fact]
    public void PlainHttpBaseUrl_FailsUnlessLoopback()
    {
        var o = Valid();
        o.BaseUrl = "http://api.mercadopago.com";
        Run(o).Failed.Should().BeTrue();
        o.BaseUrl = "http://localhost:5999";
        Run(o).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void SimulatorMode_NeedsNoAccessToken_ButStillNeedsTheWebhookSecret()
    {
        var o = Valid();
        o.AccessToken = "";
        o.UseSimulator = true;
        Run(o).Succeeded.Should().BeTrue();
        o.WebhookSecret = "";
        Run(o).Failed.Should().BeTrue();
    }
}
