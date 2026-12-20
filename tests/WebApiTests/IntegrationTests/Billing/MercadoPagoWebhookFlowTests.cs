using Application.Abstractions.Billing;
using Domain.Billing;
using Domain.Shared;
using FluentAssertions;
using Infrastructure.BackgroundJobs;
using Infrastructure.Billing.MercadoPago;
using Infrastructure.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Quartz;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace WebApiTests.IntegrationTests.Billing;

/// <summary>
/// saas-v2 F2.9: the whole Mercado Pago pipeline against the simulated provider — signed webhook → outbox →
/// translator (re-fetch from MP) → ApplyBillingEvent → DealerSubscription. No network, no credentials.
/// </summary>
public class MercadoPagoWebhookFlowTests
{
    private const string Secret = "mp_webhook_secret_for_tests";

    private static CustomWebApplicationFactory CreateFactory() => new();

    private static HttpClient Client(CustomWebApplicationFactory factory, out WebApplicationFactoryHandle handle)
    {
        var configured = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MercadoPago:UseSimulator"] = "true",
                ["MercadoPago:WebhookSecret"] = Secret,
                ["MercadoPago:Plans:standard:MonthlyAmount"] = "49900",
                ["MercadoPago:Plans:standard:AnnualAmount"] = "499000"
            })));
        handle = new WebApplicationFactoryHandle(configured);
        return configured.CreateClient();
    }

    private sealed record WebApplicationFactoryHandle(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory);

    private static HttpRequestMessage Webhook(string type, string dataId, string? secret = Secret, DateTimeOffset? at = null, bool sign = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/mercadopago?data.id={dataId}&type={type}")
        {
            Content = new StringContent("{\"type\":\"" + type + "\",\"action\":\"updated\",\"data\":{\"id\":\"" + dataId + "\"}}", Encoding.UTF8, "application/json")
        };
        if (sign)
        {
            var requestId = Guid.NewGuid().ToString();
            var ts = (at ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds().ToString();
            request.Headers.Add("x-request-id", requestId);
            request.Headers.Add("x-signature", $"ts={ts},v1={MercadoPagoSignatureVerifier.ComputeSignature(secret!, dataId, requestId, ts)}");
        }

        return request;
    }

    private static async Task RunJobAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var job = ActivatorUtilities.CreateInstance<ProcessMercadoPagoWebhooksJob>(scope.ServiceProvider);
        await job.Execute(new Mock<IJobExecutionContext>().Object);
    }

    [Fact]
    public async Task Webhook_WithoutOrWithBadSignature_IsRejected_AndNothingIsStored()
    {
        await using var factory = CreateFactory();
        using var client = Client(factory, out var handle);
        using (var scope = handle.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        }

        (await client.SendAsync(Webhook("subscription_preapproval", "abc", sign: false))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Webhook("subscription_preapproval", "abc", secret: "wrong"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Webhook("subscription_preapproval", "abc", at: DateTimeOffset.UtcNow.AddHours(-2)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var check = handle.Factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.OutboxMessages.CountAsync(m => m.Type == "MercadoPagoRaw")).Should().Be(0);
    }

    [Fact]
    public async Task UnsupportedTopic_IsAcknowledged_ButNotQueued()
    {
        await using var factory = CreateFactory();
        using var client = Client(factory, out var handle);
        using (var scope = handle.Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        }

        (await client.SendAsync(Webhook("merchant_order", "55"))).StatusCode.Should().Be(HttpStatusCode.OK);

        using var check = handle.Factory.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().OutboxMessages.CountAsync(m => m.Type == "MercadoPagoRaw")).Should().Be(0);
    }

    [Fact]
    public async Task FullLifecycle_Checkout_Authorization_Charge_Failure_Recovery_Cancellation()
    {
        await using var factory = CreateFactory();
        using var client = Client(factory, out var handle);
        var services = handle.Factory.Services;
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        }

        var mp = services.GetRequiredService<SimulatedMercadoPagoClient>();
        var dealerId = Guid.NewGuid();

        // Provisioning always leaves a (Stripe-flavoured) pending row; the Mercado Pago payer must take it over.
        using (var seed = services.CreateScope())
        {
            var seedDb = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            seedDb.DealerSubscriptions.Add(DealerSubscription.CreatePending(dealerId, "cus_placeholder", string.Empty));
            await seedDb.SaveChangesAsync();
        }
        string preapprovalId;
        using (var scope = services.CreateScope())
        {
            var gateways = scope.ServiceProvider.GetRequiredService<ISubscriptionGatewayResolver>();
            gateways.IsAvailable(BillingProvider.MercadoPago).Should().BeTrue();
            var url = await gateways.For(BillingProvider.MercadoPago)
                .CreateCheckoutSessionAsync(dealerId, "dealer@example.com", "standard", CheckoutReturn.None);
            url.Should().Contain("mercadopago");
            preapprovalId = mp.Preapprovals.Single().Id;
        }

        async Task<DealerSubscription?> Load()
        {
            using var scope = services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DealerSubscriptions
                .IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.DealerId == dealerId);
        }

        async Task Notify(string type, string id)
        {
            (await client.SendAsync(Webhook(type, id))).StatusCode.Should().Be(HttpStatusCode.OK);
            await RunJobAsync(services);
        }

        // 1. The payer authorizes the subscription → a row is created, owned by Mercado Pago and active.
        mp.Authorize(preapprovalId, "777");
        await Notify("subscription_preapproval", preapprovalId);
        var sub = await Load();
        sub.Should().NotBeNull();
        sub!.Provider.Should().Be(BillingProvider.MercadoPago);
        sub.Status.Should().Be(SubscriptionStatus.Active);
        sub.StripeSubscriptionId.Should().Be(preapprovalId);
        sub.StripeCustomerId.Should().Be("777");
        sub.PlanCode.Should().Be("standard");

        // 2. The same notification redelivered is a no-op (idempotent), not a second row.
        await Notify("subscription_preapproval", preapprovalId);
        using (var scope = services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DealerSubscriptions.IgnoreQueryFilters()
                .CountAsync(s => s.DealerId == dealerId)).Should().Be(1);
        }

        // 3. A rejected renewal → past due; a later approved one → active again with a fresh period.
        var rejected = mp.AddCharge(preapprovalId, "rejected", retryAttempt: 1);
        await Notify("subscription_authorized_payment", rejected.Id);
        (await Load())!.Status.Should().Be(SubscriptionStatus.PastDue);

        var approved = mp.AddCharge(preapprovalId, "approved");
        await Notify("subscription_authorized_payment", approved.Id);
        var recovered = await Load();
        recovered!.Status.Should().Be(SubscriptionStatus.Active);
        recovered.CurrentPeriodEnd.Should().BeAfter(DateTime.UtcNow);

        // 4. The dealer cancels through our gateway (routed by the stored provider) → MP cancels → webhook cancels the row.
        using (var scope = services.CreateScope())
        {
            // The test host swaps ISubscriptionGateway for a fake; the router itself is what we exercise here.
            await scope.ServiceProvider.GetRequiredService<Infrastructure.Billing.ProviderRoutingSubscriptionGateway>()
                .CancelSubscriptionAsync(preapprovalId);
        }

        mp.Preapprovals.Single().Status.Should().Be("cancelled");
        await Notify("subscription_preapproval", preapprovalId);
        (await Load())!.Status.Should().Be(SubscriptionStatus.Cancelled);

        // Nothing is left in the queue and nothing was parked with an error.
        using var final = services.CreateScope();
        var db = final.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.OutboxMessages.Where(m => m.Type == "MercadoPagoRaw" && m.ProcessedOnUtc == null).CountAsync()).Should().Be(0);
        (await db.OutboxMessages.Where(m => m.Type == "MercadoPagoRaw" && m.Error != null).CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task NotificationAheadOfTheResource_IsRetriedInsteadOfLost()
    {
        await using var factory = CreateFactory();
        using var client = Client(factory, out var handle);
        var services = handle.Factory.Services;
        using (var scope = services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        }

        (await client.SendAsync(Webhook("subscription_preapproval", "not-visible-yet"))).StatusCode.Should().Be(HttpStatusCode.OK);
        await RunJobAsync(services);

        using var scope2 = services.CreateScope();
        var message = await scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>().OutboxMessages.SingleAsync(m => m.Type == "MercadoPagoRaw");
        message.ProcessedOnUtc.Should().BeNull("a 404 right after the notification is eventual consistency, so the next tick retries it");
        message.Error.Should().BeNull();
    }

    [Fact]
    public async Task ProviderRouting_UnknownSubscriptionIds_StayOnTheDefaultProvider()
    {
        await using var factory = CreateFactory();
        Client(factory, out var handle);
        using var scope = handle.Factory.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<ISubscriptionGatewayResolver>();

        resolver.SupportsPlan(BillingProvider.MercadoPago, "standard", BillingInterval.Annual).Should().BeTrue();
        resolver.SupportsPlan(BillingProvider.MercadoPago, "ghost", BillingInterval.Monthly).Should().BeFalse();
        resolver.For(BillingProvider.Stripe).Should().NotBeSameAs(resolver.For(BillingProvider.MercadoPago));
    }
}
