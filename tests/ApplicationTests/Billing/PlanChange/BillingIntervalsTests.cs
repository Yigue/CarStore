using Application.Abstractions.Billing;
using FluentAssertions;
using Xunit;

namespace ApplicationTests.Billing.PlanChange;

public class BillingIntervalsTests
{
    [Theory]
    [InlineData(null, BillingInterval.Monthly)]
    [InlineData("", BillingInterval.Monthly)]
    [InlineData("monthly", BillingInterval.Monthly)]
    [InlineData("ANNUAL", BillingInterval.Annual)]
    [InlineData("annual", BillingInterval.Annual)]
    public void KnownValues_Parse(string? value, BillingInterval expected)
    {
        BillingIntervals.TryParse(value, out var interval).Should().BeTrue();
        interval.Should().Be(expected);
    }

    [Theory]
    [InlineData("yearly")]
    [InlineData("weekly")]
    public void UnknownValues_Fail(string value)
    {
        BillingIntervals.TryParse(value, out _).Should().BeFalse();
    }
}
