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
    public void ExpandedStateChanges_NotifyOncePerExpansionOperation()
    {
        var state = new WorkItemViewState();
        var notifications = 0;
        state.ExpandedStateChanged += () => notifications++;

        state.SetExpanded(Id(1), true);
        state.SetExpanded(Id(1), true);
        state.SetScopeExpanded([Id(2), Id(3)], true);
        state.SetSectionExpanded("work-items-unplanned-Backlog", false);

        Assert.Equal(3, notifications);
    }

    [Fact]
    public void ContextChanges_PreserveOtherValuesAcrossViewFilterSearchAndSelectionChanges()
    {
        var state = new WorkItemViewState();
        var selectedItemId = Id(10);
        var expandedNodeId = Id(12);
        var planId = Id(20);

        state.SetFilters(WorkItemStatus.InProgress, WorkItemKind.Design);
        state.SetPlanFilter(planId);
        state.SetSearchText("migration");
        state.SetSelectedItem(selectedItemId);
        state.SetExpanded(expandedNodeId, true);
        state.SetView("list");

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.InProgress, state.Context.StatusFilter);
        Assert.Equal(WorkItemKind.Design, state.Context.KindFilter);
        Assert.Equal(planId, state.Context.PlanFilter);
        Assert.Equal("migration", state.Context.SearchText);
        Assert.Equal(selectedItemId, state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));

        state.SetFilters(WorkItemStatus.Ready, null);
        state.SetSearchText("navigation");

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.Ready, state.Context.StatusFilter);
        Assert.Null(state.Context.KindFilter);
        Assert.Equal(planId, state.Context.PlanFilter);
        Assert.Equal("navigation", state.Context.SearchText);
        Assert.Equal(selectedItemId, state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));

        state.SetSelectedItem(Id(11));

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.Ready, state.Context.StatusFilter);
        Assert.Null(state.Context.KindFilter);
        Assert.Equal(planId, state.Context.PlanFilter);
        Assert.Equal("navigation", state.Context.SearchText);
        Assert.Equal(Id(11), state.Context.SelectedItemId);
        Assert.True(state.IsExpanded(expandedNodeId));
    }

    [Fact]
    public void FilterItems_AppliesSearchStatusKindAndPlanFilters()
    {
        var planId = Id(20);
        var items = new[]
        {
            Item(1, "Project migration", "Move existing records", WorkItemStatus.Ready, WorkItemKind.Design, planId),
            Item(2, "Project migration", "", WorkItemStatus.Backlog, WorkItemKind.Design, planId),
            Item(3, "Project migration", "", WorkItemStatus.Ready, WorkItemKind.General, planId),
            Item(4, "Project migration", "", WorkItemStatus.Ready, WorkItemKind.Design, Id(21)),
            Item(5, "Unrelated work", "", WorkItemStatus.Ready, WorkItemKind.Design, planId)
        };
        var state = new WorkItemViewState();
        state.SetFilters(WorkItemStatus.Ready, WorkItemKind.Design);
        state.SetPlanFilter(planId);
        state.SetSearchText("EXISTING");

        var matching = state.FilterItems(items);

        Assert.Equal([items[0]], matching);
    }

    [Fact]
    public void PageReload_RestoresContextFromUrlAndExpansionFromSessionState()
    {
        var savedState = new WorkItemViewState();
        var selectedItemId = Id(10);
        var expandedNodeId = Id(12);
        savedState.SetView("list");
        savedState.SetFilters(WorkItemStatus.Blocked, WorkItemKind.Implementation);
        savedState.SetPlanFilter(Id(20));
        savedState.SetSearchText("refresh");
        savedState.SetSelectedItem(selectedItemId);
        savedState.SetExpanded(expandedNodeId, true);

        var url = savedState.WriteUrl("https://localhost/work-items?keep=retained");
        var serializedExpansion = savedState.SerializeExpandedState();
        var reloadedState = new WorkItemViewState();

        reloadedState.ReadUrl(url);
        reloadedState.RestoreExpandedState(serializedExpansion);

        Assert.Equal("list", reloadedState.Context.View);
        Assert.Equal(WorkItemStatus.Blocked, reloadedState.Context.StatusFilter);
        Assert.Equal(WorkItemKind.Implementation, reloadedState.Context.KindFilter);
        Assert.Equal(Id(20), reloadedState.Context.PlanFilter);
        Assert.Equal("refresh", reloadedState.Context.SearchText);
        Assert.Equal(selectedItemId, reloadedState.Context.SelectedItemId);
        Assert.True(reloadedState.IsExpanded(expandedNodeId));
    }

    [Fact]
    public void ReadUrl_RestoresValidContextAndWriteUrlPreservesUnrelatedQueryValues()
    {
        var state = new WorkItemViewState();

        state.ReadUrl("https://localhost/work-items?keep=one&keep=two&view=list&status=inProgress&kind=design&plan=00000000-0000-0000-0000-000000000020&search=two%20words&item=00000000-0000-0000-0000-000000000010#panel");

        Assert.Equal("list", state.Context.View);
        Assert.Equal(WorkItemStatus.InProgress, state.Context.StatusFilter);
        Assert.Equal(WorkItemKind.Design, state.Context.KindFilter);
        Assert.Equal(Id(20), state.Context.PlanFilter);
        Assert.Equal("two words", state.Context.SearchText);
        Assert.Equal(Id(10), state.Context.SelectedItemId);

        var result = state.WriteUrl("https://localhost/work-items?keep=one&keep=two&status=blocked&obsolete=value#panel");
        var query = new Uri(result).Query.TrimStart('?').Split('&')
            .Select(pair => pair.Split('=', 2))
            .GroupBy(pair => Uri.UnescapeDataString(pair[0]))
            .ToDictionary(
                group => group.Key,
                group => group.Select(pair => Uri.UnescapeDataString(pair[1])).ToArray());

        Assert.Equal(["one", "two"], query["keep"]);
        Assert.Equal("value", query["obsolete"][0]);
        Assert.Equal("list", query["view"][0]);
        Assert.Equal("inProgress", query["status"][0]);
        Assert.Equal("design", query["kind"][0]);
        Assert.Equal(Id(20).ToString("D"), query["plan"][0]);
        Assert.Equal("two words", query["search"][0]);
        Assert.Equal(Id(10).ToString("D"), query["item"][0]);
        Assert.EndsWith("#panel", result);
    }

    [Fact]
    public void ReadUrl_IgnoresInvalidValuesAndUsesSafeDefaults()
    {
        var state = new WorkItemViewState();

        state.ReadUrl("https://localhost/work-items?view=unknown&status=10&kind=0&plan=invalid&item=bad&search=next");

        Assert.Equal(WorkItemViewContext.Default.View, state.Context.View);
        Assert.Null(state.Context.StatusFilter);
        Assert.Null(state.Context.KindFilter);
        Assert.Null(state.Context.PlanFilter);
        Assert.Null(state.Context.SelectedItemId);
        Assert.Equal("next", state.Context.SearchText);
    }

    [Fact]
    public void ReadUrl_MapsUnsupportedTableViewToHierarchy()
    {
        var state = new WorkItemViewState();

        state.ReadUrl("https://localhost/work-items?view=table");

        Assert.Equal("tree", state.Context.View);
    }

    [Fact]
    public void ExpandedState_CanBeSerializedAndRestoredAcrossPageInstances()
    {
        var original = new WorkItemViewState();
        original.SetExpanded(Id(1), true);
        original.SetExpanded(Id(2), true);
        original.SetExpanded(Id(3), false);
        original.SetSectionExpanded("work-items-unplanned-Backlog", false);
        original.SetSectionExpanded("work-items-unplanned-Ready", true);

        var restored = new WorkItemViewState();
        restored.RestoreExpandedState(original.SerializeExpandedState());

        Assert.True(restored.IsExpanded(Id(1)));
        Assert.True(restored.IsExpanded(Id(2)));
        Assert.False(restored.IsExpanded(Id(3)));
        Assert.False(restored.IsSectionExpanded("work-items-unplanned-Backlog", true));
        Assert.True(restored.IsSectionExpanded("work-items-unplanned-Ready", false));
    }

    [Fact]
    public void RestoreExpandedNodeIds_IgnoresMalformedOrInvalidEntries()
    {
        var state = new WorkItemViewState();

        state.RestoreExpandedNodeIds("[\"00000000-0000-0000-0000-000000000001\",\"invalid\"]");

        Assert.True(state.IsExpanded(Id(1)));
        Assert.False(state.IsExpanded(Id(2)));
    }

    [Fact]
    public void ReadUrl_IgnoresEmptySelectedItemGuid()
    {
        var state = new WorkItemViewState();

        state.ReadUrl("https://localhost/work-items?item=00000000-0000-0000-0000-000000000000");

        Assert.Null(state.Context.SelectedItemId);
    }

    [Fact]
    public void SetBranch_RoundTripsThroughUrlAndInvalidBranchIsIgnored()
    {
        var state = new WorkItemViewState();
        state.SetBranch(Id(30));

        var url = state.WriteUrl("https://localhost/work-items?branch=stale");
        var reloaded = new WorkItemViewState();
        reloaded.ReadUrl(url);

        Assert.Equal(Id(30), reloaded.Context.BranchId);
        Assert.Single(new Uri(url).Query.Split('&'), pair => pair.TrimStart('?').StartsWith("branch="));

        reloaded.ReadUrl("https://localhost/work-items?branch=invalid");
        Assert.Null(reloaded.Context.BranchId);
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

    private static WorkItemReadModel Item(
        int id,
        string title,
        string description,
        WorkItemStatus status,
        WorkItemKind kind,
        Guid? planId) =>
        new(Id(id), null, title, description, 1, status, kind, [], [], DateTimeOffset.UnixEpoch,
            null, null, 0, planId);
}
