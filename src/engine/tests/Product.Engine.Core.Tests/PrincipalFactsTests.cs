using Product.Engine.Core.Canonical;
using Product.Engine.Core.Operations;
using Xunit;

namespace Product.Engine.Core.Tests;

// The one "can act" rule (document 23, P08 step 2; document 25, B25-26): a person cannot act from their confirmed leave
// date, once disabled or deleted, or once erased. A reported leave that nobody with the right confirmed counts for
// nothing, and a row an earlier build wrote reads as confirmed.
public sealed class PrincipalFactsTests
{
    private const string Person = "00000000-0000-4000-8000-000000000201";

    [Theory]
    [InlineData("2026-11-21", true)]
    [InlineData("2026-11-22", false)]
    [InlineData("2026-11-23", false)]
    public void AConfirmedLeaveCountsFromItsDay(string today, bool canAct)
    {
        var facts = new PrincipalFacts(Person, "enabled", "2026-11-22");

        Assert.Equal(canAct, facts.CanAct(today));
        Assert.True(facts.IsInactiveOrLeaving);
    }

    [Fact]
    public void AnUnconfirmedLeaveCountsForNothing()
    {
        var facts = new PrincipalFacts(Person, "enabled", "2026-11-01", leaveConfirmed: false);

        Assert.True(facts.CanAct("2026-11-22"));
        Assert.True(facts.LeaveAwaitsConfirmation);
        Assert.True(facts.IsInactiveOrLeaving);
    }

    [Theory]
    [InlineData("disabled", false, false)]
    [InlineData("deleted", false, false)]
    [InlineData("enabled", true, false)]
    [InlineData("unknown", false, true)]
    [InlineData(null, false, true)]
    public void TheDirectoryAndErasureCountAtOnce(string? state, bool erased, bool canAct)
    {
        var facts = new PrincipalFacts(Person, state, null, erased);

        Assert.Equal(canAct, facts.CanAct("2026-11-22"));
    }

    [Fact]
    public void ARowReadsAsConfirmedUnlessItNamesAReporterAndNoConfirmation()
    {
        PrincipalFacts earlier = PrincipalFacts.FromRow(Person, CanonicalJson.Parse("{\"leavesOn\":\"2026-11-20\"}"));
        PrincipalFacts reported = PrincipalFacts.FromRow(Person, CanonicalJson.Parse("{\"leavesOn\":\"2026-11-20\",\"leaveReportedBy\":\"someone\"}"));
        PrincipalFacts confirmed = PrincipalFacts.FromRow(Person, CanonicalJson.Parse("{\"leavesOn\":\"2026-11-20\",\"leaveReportedBy\":\"someone\",\"leaveConfirmedBy\":\"admin\"}"));
        PrincipalFacts none = PrincipalFacts.FromRow(Person, null);

        Assert.False(earlier.CanAct("2026-11-22"));
        Assert.True(reported.CanAct("2026-11-22"));
        Assert.False(confirmed.CanAct("2026-11-22"));
        Assert.True(none.CanAct("2026-11-22"));
    }
}
