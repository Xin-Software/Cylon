using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.WorkItems;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemHierarchyTests
{
    [Fact]
    public void Search_ExpandsAncestorsAndResetsTemporaryCollapse()
    {
        var state = new WorkItemViewState();
        state.SetSearchText("Item 3");
        var hierarchy = new WorkItemHierarchy(state);
        var tree = WorkItemTree.Build([Item(1, null), Item(2, 1), Item(3, 2)]);

        Assert.Equal([Id(1), Id(2), Id(3)], hierarchy.Groups(tree, new Dictionary<Guid, string>()).Single().Rows.Select(row => row.Entry.Item.Id));
        hierarchy.ToggleItem(Id(1), true);
        Assert.Equal([Id(1)], hierarchy.Groups(tree, new Dictionary<Guid, string>()).Single().Rows.Select(row => row.Entry.Item.Id));
        hierarchy.SearchChanged();
        Assert.Equal([Id(1), Id(2), Id(3)], hierarchy.Groups(tree, new Dictionary<Guid, string>()).Single().Rows.Select(row => row.Entry.Item.Id));
    }

    [Fact]
    public void KeyboardTargets_FollowVisibleRowsAndSkipCollapsedChildren()
    {
        var state = new WorkItemViewState();
        var hierarchy = new WorkItemHierarchy(state);
        var tree = WorkItemTree.Build([Item(1, null), Item(2, 1), Item(3, null)]);
        var groups = hierarchy.Groups(tree, new Dictionary<Guid, string>());

        Assert.Equal(Id(3), hierarchy.HandleKeyboard(groups, Id(1), "ArrowDown")?.Target);
        Assert.Equal(Id(1), hierarchy.HandleKeyboard(groups, Id(3), "Home")?.Target);
        Assert.Equal(Id(3), hierarchy.HandleKeyboard(groups, Id(1), "End")?.Target);
        Assert.Null(hierarchy.HandleKeyboard(groups, Id(1), "ArrowUp")?.Target);
    }

    [Fact]
    public void Groups_OrderPlansAndKeepMatchingAncestorContext()
    {
        var state = new WorkItemViewState();
        state.SetSearchText("Item 3");
        var hierarchy = new WorkItemHierarchy(state);
        var tree = WorkItemTree.Build([
            Item(1, null) with { PlanId = Id(11) },
            Item(3, 1) with { PlanId = Id(11) },
            Item(30, null) with { PlanId = Id(10) },
            Item(31, null)
        ]);
        var groups = hierarchy.Groups(tree, new Dictionary<Guid, string> { [Id(11)] = "Zulu", [Id(10)] = "Alpha" });

        Assert.Equal([Id(10), Id(11), (Guid?)null], groups.Select(group => group.PlanId));
        Assert.Equal([Id(1), Id(3)], groups[1].Rows.Select(row => row.Entry.Item.Id));
        Assert.Equal([false, true], groups[1].Rows.Select(row => row.Entry.IsDirectMatch));
        Assert.Equal(1, groups[1].DirectMatchCount);
        Assert.Equal(Id(1), hierarchy.HandleKeyboard(groups, Id(30), "ArrowDown")?.Target);
    }

    [Fact]
    public void KeyboardExpansion_OpensAndClosesParentButLeavesLeafUnchanged()
    {
        var state = new WorkItemViewState();
        var hierarchy = new WorkItemHierarchy(state);
        var tree = WorkItemTree.Build([Item(1, null), Item(2, 1)]);
        var titles = new Dictionary<Guid, string>();

        Assert.True(hierarchy.HandleKeyboard(hierarchy.Groups(tree, titles), Id(1), "ArrowRight")?.ExpansionChanged);
        Assert.True(state.IsExpanded(Id(1)));
        Assert.False(hierarchy.HandleKeyboard(hierarchy.Groups(tree, titles), Id(2), "ArrowRight")?.ExpansionChanged);
        Assert.False(state.IsExpanded(Id(2)));
        hierarchy.HandleKeyboard(hierarchy.Groups(tree, titles), Id(1), "ArrowLeft");
        Assert.False(state.IsExpanded(Id(1)));
    }

    [Fact]
    public void GroupToggle_ClosesAndReturnsFirstRowThenReopensWithoutFocusTarget()
    {
        var state = new WorkItemViewState();
        var hierarchy = new WorkItemHierarchy(state);
        var tree = WorkItemTree.Build([Item(1, null) with { PlanId = Id(11) }]);
        var titles = new Dictionary<Guid, string>();

        Assert.Equal(Id(1), hierarchy.ToggleGroup(hierarchy.Groups(tree, titles), Id(11)));
        Assert.False(state.IsSectionExpanded(WorkItemHierarchy.SectionId(Id(11)), true));
        Assert.Null(hierarchy.ToggleGroup(hierarchy.Groups(tree, titles), Id(11)));
        Assert.True(state.IsSectionExpanded(WorkItemHierarchy.SectionId(Id(11)), true));
    }

    [Fact]
    public void Selection_OpensPlanAndAncestors()
    {
        var state = new WorkItemViewState();
        var hierarchy = new WorkItemHierarchy(state);
        var items = new[] { Item(1, null) with { PlanId = Id(11) }, Item(2, 1) with { PlanId = Id(11) }, Item(3, 2) with { PlanId = Id(11) } };
        state.SetSectionExpanded(WorkItemHierarchy.SectionId(Id(11)), false);

        hierarchy.OpenSelectedPath(items[2], items);

        Assert.True(state.IsSectionExpanded(WorkItemHierarchy.SectionId(Id(11)), true));
        Assert.True(state.IsExpanded(Id(1)));
        Assert.True(state.IsExpanded(Id(2)));
    }

    [Fact]
    public void BulkActions_OnlyChangeFilteredGroupsAndExpandableRows()
    {
        var state = new WorkItemViewState();
        var hierarchy = new WorkItemHierarchy(state);
        var items = new[] { Item(1, null) with { PlanId = Id(11) }, Item(2, 1) with { PlanId = Id(11) }, Item(3, null) with { PlanId = Id(12) } };
        state.SetExpanded(Id(3), true);
        state.SetSearchText("Item 2");
        var scope = hierarchy.FilteredScope(WorkItemTree.Build(items));

        hierarchy.CollapseScope(scope);
        Assert.False(state.IsSectionExpanded(WorkItemHierarchy.SectionId(Id(11)), true));
        Assert.True(state.IsSectionExpanded(WorkItemHierarchy.SectionId(Id(12)), true));
        Assert.True(state.IsExpanded(Id(3)));
        hierarchy.ExpandScope(scope);
        Assert.True(state.IsExpanded(Id(1)));
        Assert.False(state.IsExpanded(Id(2)));
    }

    private static WorkItemReadModel Item(int id, int? parentId) => new(
        Id(id), parentId is { } parent ? Id(parent) : null, $"Item {id}", "", 1,
        WorkItemStatus.Backlog, WorkItemKind.General, [], [], DateTimeOffset.UnixEpoch, null, null, 0);

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
