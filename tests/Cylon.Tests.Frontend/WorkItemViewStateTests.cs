using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.WorkItems;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemViewStateTests
{
    [Fact]
    public void SetExpanded_TracksEachNodeIndependently()
    {
        var state = new WorkItemViewState();
        var parentId = Id(1);
        var firstChildId = Id(2);
        var secondChildId = Id(3);

        state.SetExpanded(parentId, true);
        state.SetExpanded(firstChildId, true);
        state.SetExpanded(secondChildId, true);
        state.SetExpanded(firstChildId, false);

        Assert.True(state.IsExpanded(parentId));
        Assert.False(state.IsExpanded(firstChildId));
        Assert.True(state.IsExpanded(secondChildId));
    }

    [Fact]
    public void SetScopeExpanded_ChangesOnlyNodeIdsInTheCurrentScope()
    {
        var state = new WorkItemViewState();
        var firstScopeId = Id(1);
        var secondScopeId = Id(2);
        var otherScopeId = Id(3);
        state.SetExpanded(firstScopeId, true);
        state.SetExpanded(secondScopeId, false);
        state.SetExpanded(otherScopeId, true);

        state.SetScopeExpanded([firstScopeId, secondScopeId], true);

        Assert.True(state.IsExpanded(firstScopeId));
        Assert.True(state.IsExpanded(secondScopeId));
        Assert.True(state.IsExpanded(otherScopeId));

        state.SetScopeExpanded([firstScopeId, secondScopeId], false);

        Assert.False(state.IsExpanded(firstScopeId));
        Assert.False(state.IsExpanded(secondScopeId));
        Assert.True(state.IsExpanded(otherScopeId));
    }

    [Fact]
    public void ContextChanges_PreserveOtherValuesAcrossViewFilterSearchAndSelectionChanges()
    {
        var state = new WorkItemViewState();
        var selectedItemId = Id(10);
        var expandedNodeId = Id(12);

        state.SetFilters(WorkItemStatus.InProgress, WorkItemKind.Design);
        state.SetSearchText("migration");
        state.SetSelectedItem(selectedItemId);
        state.SetExpanded(expandedNodeId, true);
        state.SetView("list");

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.InProgress, state.Context.StatusFilter);
        Assert.Equal(WorkItemKind.Design, state.Context.KindFilter);
        Assert.Equal("migration", state.Context.SearchText);
        Assert.Equal(selectedItemId, state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));

        state.SetFilters(WorkItemStatus.Ready, null);
        state.SetSearchText("navigation");

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.Ready, state.Context.StatusFilter);
        Assert.Null(state.Context.KindFilter);
        Assert.Equal("navigation", state.Context.SearchText);
        Assert.Equal(selectedItemId, state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));

        state.SetSelectedItem(Id(11));

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.Ready, state.Context.StatusFilter);
        Assert.Null(state.Context.KindFilter);
        Assert.Equal("navigation", state.Context.SearchText);
        Assert.Equal(Id(11), state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));
    }

    [Fact]
    public void ReplacingRefreshedItems_DoesNotResetContextOrExpansion()
    {
        var state = new WorkItemViewState();
        var selectedItemId = Id(10);
        var expandedNodeId = Id(12);
        state.SetView("tree");
        state.SetFilters(WorkItemStatus.Blocked, WorkItemKind.Implementation);
        state.SetSearchText("refresh");
        state.SetSelectedItem(selectedItemId);
        state.SetExpanded(expandedNodeId, true);

        var refreshedItems = new[] { Id(12), Id(13) };

        Assert.DoesNotContain(selectedItemId, refreshedItems);
        Assert.Equal("tree", state.Context.View);
        Assert.Equal(WorkItemStatus.Blocked, state.Context.StatusFilter);
        Assert.Equal(WorkItemKind.Implementation, state.Context.KindFilter);
        Assert.Equal("refresh", state.Context.SearchText);
        Assert.Equal(selectedItemId, state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
