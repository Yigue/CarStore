using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace WebApiTests.IntegrationTests.Billing;

/// <summary>saas-v2 F2.4: the UI only offers payment methods the deployment can really charge through.</summary>
public class PaymentMethodsEndpointTests
{
    private static async Task<JsonElement> GetAsync(CustomWebApplicationFactory factory, bool mercadoPago)
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
        {
            if (mercadoPago)
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MercadoPago:UseSimulator"] = "true",
                    ["MercadoPago:WebhookSecret"] = "s",
                    ["MercadoPago:Plans:standard:MonthlyAmount"] = "49900.50",
                    ["MercadoPago:Plans:standard:AnnualAmount"] = "499000"
                });
            }
        })).CreateClient();

        var response = await client.GetAsync("/api/v1/billing/payment-methods");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task WithoutMercadoPago_OnlyStripeIsOffered()
    {
        await using var factory = new CustomWebApplicationFactory();
        var methods = await GetAsync(factory, mercadoPago: false);

        methods.GetArrayLength().Should().Be(1);
        methods[0].GetProperty("provider").GetString().Should().Be("stripe");
    }

    [Fact]
    public async Task WithMercadoPago_ItsArsPriceTableIsAdvertisedInMinorUnits()
    {
        await using var factory = new CustomWebApplicationFactory();
        var methods = await GetAsync(factory, mercadoPago: true);

        methods.GetArrayLength().Should().Be(2);
        var mp = methods[1];
        mp.GetProperty("provider").GetString().Should().Be("mercadopago");
        mp.GetProperty("currency").GetString().Should().Be("ARS");
        var plan = mp.GetProperty("plans")[0];
        plan.GetProperty("planCode").GetString().Should().Be("standard");
        plan.GetProperty("monthlyAmountMinor").GetInt64().Should().Be(4_990_050);
        plan.GetProperty("annualAmountMinor").GetInt64().Should().Be(49_900_000);
    }
}
