using Application.Abstractions.Billing;
using Application.Abstractions.Tenancy;
using Application.Branches;
using Application.UnitTests;
using Domain.Billing;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace ApplicationTests.Branches;

/// <summary>saas-v2 F1: the main branch is in every plan; extra branches need the multi_branch feature.</summary>
public class BranchPlanGatingTests
{
    private readonly Guid _dealerId = Guid.NewGuid();

    private (TestApplicationDbContext Context, CreateBranchCommandHandler Handler) Arrange(IReadOnlyList<string> features, bool gatingEnabled = true)
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var context = new TestApplicationDbContext(options, _dealerId);
        context.DealerSubscriptions.Add(DealerSubscription.Create(_dealerId, "cus_1", "sub_1", "price_basico_m", planCode: "basico"));
        context.SaveChanges();

        var catalog = new Mock<IPlanCatalog>();
        catalog.SetupGet(c => c.FeatureGatingEnabled).Returns(gatingEnabled);
        catalog.Setup(c => c.GetFeaturesAsync("basico", It.IsAny<CancellationToken>())).ReturnsAsync(features);

        var tenant = Mock.Of<ICurrentTenantService>(t => t.DealerId == _dealerId && t.HasTenant == true);
        return (context, new CreateBranchCommandHandler(context, tenant, catalog.Object));
    }

    [Fact]
    public async Task FirstBranch_IsAllowed_EvenWithoutMultiBranch()
    {
        var (context, handler) = Arrange(Array.Empty<string>());

        var result = await handler.Handle(new CreateBranchCommand("Casa central"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await context.Branches.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SecondBranch_WithoutMultiBranch_IsForbidden()
    {
        var (context, handler) = Arrange(Array.Empty<string>());
        await handler.Handle(new CreateBranchCommand("Casa central"), CancellationToken.None);

        var result = await handler.Handle(new CreateBranchCommand("Sucursal Norte"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("plan.feature_unavailable");
        (await context.Branches.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SecondBranch_WithMultiBranch_IsAllowed()
    {
        var (_, handler) = Arrange(new[] { PlanFeatures.MultiBranch });
        await handler.Handle(new CreateBranchCommand("Casa central"), CancellationToken.None);

        var result = await handler.Handle(new CreateBranchCommand("Sucursal Norte"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SecondBranch_WhenNoPlanDeclaresFeatures_IsAllowed()
    {
        var (_, handler) = Arrange(Array.Empty<string>(), gatingEnabled: false);
        await handler.Handle(new CreateBranchCommand("Casa central"), CancellationToken.None);

        var result = await handler.Handle(new CreateBranchCommand("Sucursal Norte"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }
}
