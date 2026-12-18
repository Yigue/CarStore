using Application.Trial;
using FluentAssertions;
using Xunit;

namespace Application.UnitTests.Trial;

public class TrialActivationPolicyTests
{
    private static readonly DateTime TrialEnds = new(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime TrialStart = TrialEnds.AddDays(-14);

    [Theory]
    [InlineData(0.5, 1)]   // first day
    [InlineData(2.5, 3)]   // third day
    [InlineData(6.5, 7)]   // seventh day
    public void ActivationDay_IsDue_OnDays1_3_And7(double daysIntoTrial, int expected)
    {
        TrialActivationPolicy.ActivationDayFor(TrialEnds, TrialStart.AddDays(daysIntoTrial)).Should().Be(expected);
    }

    [Theory]
    [InlineData(1.5)]  // day 2
    [InlineData(4.5)]  // day 5
    [InlineData(10.5)] // day 11
    public void NoEmail_OnOtherDays(double daysIntoTrial)
    {
        TrialActivationPolicy.ActivationDayFor(TrialEnds, TrialStart.AddDays(daysIntoTrial)).Should().BeNull();
    }

    [Fact]
    public void NoEmail_BeforeTheTrialStartsOrAfterItEnds()
    {
        TrialActivationPolicy.ActivationDayFor(TrialEnds, TrialStart.AddHours(-1)).Should().BeNull();
        TrialActivationPolicy.ActivationDayFor(TrialEnds, TrialEnds).Should().BeNull();
        TrialActivationPolicy.ActivationDayFor(TrialEnds, TrialEnds.AddDays(1)).Should().BeNull();
    }

    [Fact]
    public void Messages_ListOnlyPendingStepsInSpanish()
    {
        var (subject, body, inApp) = TrialActivationMessages.Build(3, ["branding", "invite_user"]);

        subject.Should().Contain("3 días");
        body.Should().Contain("Subí el logo").And.Contain("Invitá a tu equipo");
        body.Should().NotContain("Cargá tu primer auto");
        inApp.Should().Contain("2 paso(s)");
    }
}
