using Application.Abstractions.Billing;
using Application.Platform.Metrics.GetSaasMetrics;
using Domain.Billing;
using Domain.Cars;
using Domain.Cars.Attributes;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;
using DealerSettingsEntity = Domain.DealerSettings.DealerSettings;

namespace Application.UnitTests.Platform;

/// <summary>saas-v2 F6.3: platform business metrics.</summary>
public sealed class GetSaasMetricsQueryHandlerTests
{
    // A minute ahead: domain methods such as Cancel() stamp DateTime.UtcNow themselves.
    private static readonly DateTime Now = DateTime.UtcNow.AddMinutes(1);

    private static readonly PlanDetails Basico = new("basico", "price_b_m", 10_000, "usd", "month", 14, "price_b_y", 100_000, "usd");
    private static readonly PlanDetails Pro = new("profesional", "price_p_m", 30_000, "usd", "month", 14);

    private static TestApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TestApplicationDbContext(options, Guid.Empty);
    }

    private static GetSaasMetricsQueryHandler Handler(TestApplicationDbContext context)
    {
        var catalog = new Mock<IPlanCatalog>();
        catalog.Setup(c => c.GetAsync("basico", It.IsAny<CancellationToken>())).ReturnsAsync(Basico);
        catalog.Setup(c => c.GetAsync("profesional", It.IsAny<CancellationToken>())).ReturnsAsync(Pro);
        return new GetSaasMetricsQueryHandler(context, catalog.Object, Mock.Of<IDateTimeProvider>(c => c.UtcNow == Now));
    }

    private static DealerSubscription Paying(string planCode, string priceId, DateTime? trialEnded = null)
    {
        var sub = DealerSubscription.Create(Guid.NewGuid(), "cus", "sub_" + Guid.NewGuid().ToString("N"), priceId, trialEnded, planCode);
        sub.Activate(sub.StripeSubscriptionId!, Now.AddDays(-1), Now.AddDays(29));
        return sub;
    }

    private static async Task<SaasMetricsResponse> Run(TestApplicationDbContext context, int window = 30)
    {
        Result<SaasMetricsResponse> result = await Handler(context).Handle(new GetSaasMetricsQuery(window), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    [Fact]
    public async Task Mrr_CountsOnlyPayingSubscriptions_AndSpreadsAnnualPricesOverTwelveMonths()
    {
        using TestApplicationDbContext context = CreateContext();
        context.DealerSubscriptions.AddRange(
            Paying("basico", "price_b_m"),
            Paying("basico", "price_b_y"),
            Paying("profesional", "price_p_m"),
            DealerSubscription.Create(Guid.NewGuid(), "cus", "sub_trial", "price_p_m", Now.AddDays(5), "profesional"));
        await context.SaveChangesAsync();

        SaasMetricsResponse metrics = await Run(context);

        metrics.PayingDealers.Should().Be(3);
        metrics.TrialingDealers.Should().Be(1);
        metrics.MrrByPlan.Should().BeEquivalentTo(new[]
        {
            new PlanMrr("profesional", 1, 30_000),
            new PlanMrr("basico", 2, 10_000 + 100_000 / 12),
        }, o => o.WithStrictOrdering());
        metrics.MrrMinor.Should().Be(30_000 + 10_000 + 100_000 / 12);
        metrics.Currency.Should().Be("usd");
    }

    [Fact]
    public async Task TrialConversion_AndChurn_UseTheWindow()
    {
        using TestApplicationDbContext context = CreateContext();
        DealerSubscription converted = Paying("basico", "price_b_m", Now.AddDays(-10));
        DealerSubscription lapsed = DealerSubscription.Create(Guid.NewGuid(), "cus", null, "price_b_m", Now.AddDays(-5), "basico");
        lapsed.Cancel();
        DealerSubscription oldTrial = Paying("basico", "price_b_m", Now.AddDays(-90));
        context.DealerSubscriptions.AddRange(converted, lapsed, oldTrial);
        await context.SaveChangesAsync();

        SaasMetricsResponse metrics = await Run(context);

        metrics.TrialConversion.Should().Be(new RateMetric(1, 2, 0.5m));
        // One cancellation in the window over (2 paying now + 1 cancelled).
        metrics.Churn.Numerator.Should().Be(1);
        metrics.Churn.Denominator.Should().Be(3);
        metrics.Churn.Rate.Should().Be(0.3333m);
    }

    [Fact]
    public async Task Activation_IsACarWithinTheFirstWeek_ForTheMaturedCohort()
    {
        using TestApplicationDbContext context = CreateContext();
        var marca = new Marca("Toyota");
        context.Marca.Add(marca);
        var modelo = new Modelo("Corolla", marca.Id);
        context.Modelo.Add(modelo);

        DealerSettingsEntity Dealer(int daysAgo)
        {
            var d = new DealerSettingsEntity(Guid.NewGuid(), "D", "d@d.com");
            context.DealerSettings.Add(d);
            context.Entry(d).Property(x => x.CreatedAt).CurrentValue = Now.AddDays(-daysAgo);
            return d;
        }

        Car CarFor(DealerSettingsEntity d, DateTime at) =>
            new(d.DealerId, marca, modelo, Color.Blue, TypeCar.Sedan, StatusCar.New, StatusServiceCar.Disponible,
                4, 5, 1600, 0, 2020, "AA" + Random.Shared.Next(100, 999) + "BB", "x", 1m, at);

        DealerSettingsEntity fast = Dealer(20);
        DealerSettingsEntity slow = Dealer(25);
        Dealer(15); // never loaded a car
        DealerSettingsEntity tooRecent = Dealer(2);
        context.Cars.AddRange(
            CarFor(fast, Now.AddDays(-19)),
            CarFor(slow, Now.AddDays(-10)),
            CarFor(tooRecent, Now.AddDays(-1)));
        await context.SaveChangesAsync();

        SaasMetricsResponse metrics = await Run(context);

        metrics.Activation.Should().Be(new RateMetric(1, 3, 0.3333m));
        metrics.Signups.Should().Be(4);
    }

    [Fact]
    public async Task CancellationReasons_AreGroupedByOutcome_AndSkipRevokedAndOldOnes()
    {
        using TestApplicationDbContext context = CreateContext();
        SubscriptionCancellation Record(CancellationReason reason, CancellationOutcome outcome, int daysAgo) =>
            SubscriptionCancellation.Record(Guid.NewGuid(), Guid.NewGuid(), reason, outcome, null, "basico", null,
                Now.AddDays(-daysAgo), Now.AddDays(10));

        SubscriptionCancellation revoked = Record(CancellationReason.TooExpensive, CancellationOutcome.Cancelled, 1);
        revoked.Revoke(Now);
        context.SubscriptionCancellations.AddRange(
            Record(CancellationReason.TooExpensive, CancellationOutcome.Cancelled, 1),
            Record(CancellationReason.TooExpensive, CancellationOutcome.RetainedWithOffer, 2),
            Record(CancellationReason.MissingFeatures, CancellationOutcome.Cancelled, 3),
            Record(CancellationReason.HardToUse, CancellationOutcome.Cancelled, 60),
            revoked);
        await context.SaveChangesAsync();

        SaasMetricsResponse metrics = await Run(context);

        metrics.CancellationReasons.Should().Equal(
            new CancellationReasonCount("TooExpensive", 1, 1),
            new CancellationReasonCount("MissingFeatures", 1, 0));
    }

    [Fact]
    public async Task EmptyPlatform_HasNullRates_AndWindowIsClamped()
    {
        using TestApplicationDbContext context = CreateContext();

        SaasMetricsResponse metrics = await Run(context, window: 5000);

        metrics.WindowDays.Should().Be(365);
        metrics.MrrMinor.Should().Be(0);
        metrics.TrialConversion.Rate.Should().BeNull();
        metrics.Churn.Rate.Should().BeNull();
        metrics.Activation.Rate.Should().BeNull();
    }
}
