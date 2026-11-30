using Cylon.Frontend.Components.Plans;

namespace Cylon.Tests.Frontend;

public sealed class PlanEditorTabNavigationTests
{
    [Theory]
    [InlineData("content", "ArrowLeft", "checklist")]
    [InlineData("content", "ArrowRight", "checklist")]
    [InlineData("checklist", "ArrowLeft", "content")]
    [InlineData("checklist", "ArrowRight", "content")]
    [InlineData("content", "Home", "content")]
    [InlineData("checklist", "Home", "content")]
    [InlineData("content", "End", "checklist")]
    [InlineData("checklist", "End", "checklist")]
    public void TargetForSelectsTheExpectedTab(string activeTab, string key, string expected)
    {
        Assert.Equal(expected, PlanEditorTabNavigation.TargetFor(activeTab, key));
    }

    [Theory]
    [InlineData("ArrowUp")]
    [InlineData("ArrowDown")]
    [InlineData("Tab")]
    [InlineData("Enter")]
    [InlineData(" ")]
    public void TargetForLeavesOtherKeysUnchanged(string key)
    {
        Assert.Null(PlanEditorTabNavigation.TargetFor("content", key));
    }
}
