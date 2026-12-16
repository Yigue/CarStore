using Application.Abstractions.Authentication;
using Application.Abstractions.Billing;
using Application.Abstractions.Tenancy;
using Application.Billing.Commands.CancelSubscription;
using Application.UnitTests;
using Domain.Billing;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SharedKernel;
using Xunit;

namespace ApplicationTests.Billing.PlanChange;

/// <summary>saas-v2 F4.3: cancellation with reason, retention offer once per dealer, and undo.</summary>
public class CancelSubscriptionCommandHandlerTests
{
    private readonly Guid _dealerId = Guid.NewGuid();
    private readonly DateTime _now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ISubscriptionGateway> _gateway = new();
    private readonly Mock<IRetentionOfferProvider> _offers = new();
    private readonly TestApplicationDbContext _context;
    private readonly DealerSubscription _subscription;

    public CancelSubscriptionCommandHandlerTests()
    {
        var options = new DbContextOptionsBuilder<TestApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new TestApplicationDbContext(options, _dealerId);
        _subscription = DealerSubscription.Create(_dealerId, "cus_1", "sub_1", "price_pro_m", _now.AddDays(-1), "profesional");
        _subscription.Activate("sub_1", _now.AddDays(-10), _now.AddDays(20));
        _context.DealerSubscriptions.Add(_subscription);
        _context.SaveChanges();
        _offers.SetupGet(o => o.Current).Returns(new RetentionOffer("coupon_50", "50% de descuento por 3 meses"));
    }

    private IDateTimeProvider Clock => Mock.Of<IDateTimeProvider>(c => c.UtcNow == _now);
    private ICurrentTenantService Tenant => Mock.Of<ICurrentTenantService>(t => t.DealerId == _dealerId && t.HasTenant == true);

    private CancelSubscriptionCommandHandler Cancel() =>
        new(_context, Tenant, Mock.Of<IUserContext>(u => u.UserId == Guid.NewGuid()), _gateway.Object, _offers.Object, Clock);

    [Fact]
    public async Task Cancel_SchedulesAtPeriodEnd_AndRecordsTheReason()
    {
        var result = await Cancel().Handle(
            new CancelSubscriptionCommand(CancellationReason.TooExpensive, "  caro  "), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Outcome.Should().Be(CancellationOutcome.Cancelled);
        result.Value.EffectiveAtUtc.Should().Be(_now.AddDays(20));
        _gateway.Verify(g => g.CancelSubscriptionAsync("sub_1", It.IsAny<CancellationToken>()), Times.Once);
        var row = await _context.SubscriptionCancellations.SingleAsync();
        row.Reason.Should().Be(CancellationReason.TooExpensive);
        row.Comment.Should().Be("caro");
        row.PlanCode.Should().Be("profesional");
    }

    [Fact]
    public async Task Cancel_Twice_IsRejected()
    {
        await Cancel().Handle(new CancelSubscriptionCommand(CancellationReason.HardToUse, null), CancellationToken.None);

        var second = await Cancel().Handle(new CancelSubscriptionCommand(CancellationReason.HardToUse, null), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Subscription.CancellationAlreadyScheduled");
    }

    [Fact]
    public async Task AcceptingTheOffer_AppliesTheCoupon_DoesNotCancel_AndIsOfferedOnlyOnce()
    {
        var result = await Cancel().Handle(
            new CancelSubscriptionCommand(CancellationReason.TooExpensive, null, AcceptRetentionOffer: true), CancellationToken.None);

        result.Value.Outcome.Should().Be(CancellationOutcome.RetainedWithOffer);
        _gateway.Verify(g => g.ApplyCouponAsync("sub_1", "coupon_50", It.IsAny<CancellationToken>()), Times.Once);
        _gateway.Verify(g => g.CancelSubscriptionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        var again = await Cancel().Handle(
            new CancelSubscriptionCommand(CancellationReason.TooExpensive, null, AcceptRetentionOffer: true), CancellationToken.None);
        again.Error.Code.Should().Be("Subscription.RetentionOfferUnavailable");

        var state = await new GetCancellationStateQueryHandler(_context, Tenant, _offers.Object, Clock)
            .Handle(new GetCancellationStateQuery(), CancellationToken.None);
        state.Value.RetentionOffer.Should().BeNull();
    }

    [Fact]
    public async Task Resume_UndoesAScheduledCancellation()
    {
        await Cancel().Handle(new CancelSubscriptionCommand(CancellationReason.Temporary, null), CancellationToken.None);
        var stateBefore = await new GetCancellationStateQueryHandler(_context, Tenant, _offers.Object, Clock)
            .Handle(new GetCancellationStateQuery(), CancellationToken.None);
        stateBefore.Value.CancellationScheduledForUtc.Should().Be(_now.AddDays(20));

        var resume = await new ResumeSubscriptionCommandHandler(_context, Tenant, _gateway.Object, Clock)
            .Handle(new ResumeSubscriptionCommand(), CancellationToken.None);

        resume.IsSuccess.Should().BeTrue();
        _gateway.Verify(g => g.ResumeSubscriptionAsync("sub_1", It.IsAny<CancellationToken>()), Times.Once);
        var stateAfter = await new GetCancellationStateQueryHandler(_context, Tenant, _offers.Object, Clock)
            .Handle(new GetCancellationStateQuery(), CancellationToken.None);
        stateAfter.Value.CancellationScheduledForUtc.Should().BeNull();
    }

    [Fact]
    public async Task Resume_WithNothingScheduled_Fails()
    {
        var resume = await new ResumeSubscriptionCommandHandler(_context, Tenant, _gateway.Object, Clock)
            .Handle(new ResumeSubscriptionCommand(), CancellationToken.None);

        resume.Error.Code.Should().Be("Subscription.NothingToResume");
    }

    [Fact]
    public void Validator_RequiresAComment_ForOther()
    {
        var validator = new CancelSubscriptionCommandValidator();
        validator.Validate(new CancelSubscriptionCommand(CancellationReason.Other, " ")).IsValid.Should().BeFalse();
        validator.Validate(new CancelSubscriptionCommand(CancellationReason.Other, "me mudo")).IsValid.Should().BeTrue();
        validator.Validate(new CancelSubscriptionCommand(CancellationReason.TooExpensive, null)).IsValid.Should().BeTrue();
    }
}
