using Cylon.Frontend.Components.Plans;

namespace Cylon.Tests.Frontend;

public sealed class PlanEditingPolicyTests
{
    [Theory]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, true)]
    public void CanEdit_RequiresNonterminalPlanWithoutUnresolvedConflict(
        bool isTerminal,
        bool hasConflict,
        bool refreshRequired,
        bool expected)
    {
        Assert.Equal(expected, PlanEditingPolicy.CanEdit(isTerminal, hasConflict, refreshRequired));
    }
}
