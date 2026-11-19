using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.WorkItems;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemTreeTests
{
    [Fact]
    public void Build_WithSixLevelsAndMissingParent_IndexesRootsAndTraversesAllItems()
    {
        var items = new[]
        {
            Item(1, null),
            Item(2, 1),
            Item(3, 2),
            Item(4, 3),
            Item(5, 4),
            Item(6, 5),
            Item(7, 6),
            Item(8, 99),
            Item(9, 8)
        };

        var tree = WorkItemTree.Build(items);
        var traversal = tree.Traverse();

        Assert.Equal([Id(1), Id(8)], tree.Roots.Select(item => item.Id));
        Assert.Same(items[1], tree.ItemsById[Id(2)]);
        Assert.Equal([Id(2)], tree.ChildrenByParentId[Id(1)].Select(item => item.Id));
        Assert.Equal(
            [Id(1), Id(2), Id(3), Id(4), Id(5), Id(6), Id(7), Id(8), Id(9)],
            traversal.Select(entry => entry.Item.Id));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 0, 1], traversal.Select(entry => entry.Depth));
    }

    [Fact]
    public void CountDescendants_WithNestedBranches_CountsAllLevels()
    {
        var tree = WorkItemTree.Build(
            [Item(1, null), Item(2, 1), Item(3, 2), Item(4, 2), Item(5, 1), Item(6, null)]);

        Assert.Equal(4, tree.CountDescendants(Id(1)));
        Assert.Equal(2, tree.CountDescendants(Id(2)));
        Assert.Equal(0, tree.CountDescendants(Id(3)));
        Assert.Equal(0, tree.CountDescendants(Id(6)));
        Assert.Equal(0, tree.CountDescendants(Id(99)));
    }

    [Fact]
    public void TraverseFrom_Cycle_VisitsEachItemOnce()
    {
        var tree = WorkItemTree.Build([Item(10, 11), Item(11, 10)]);

        var traversal = tree.TraverseFrom(Id(10));

        Assert.Equal([Id(10), Id(11)], traversal.Select(entry => entry.Item.Id));
    }

    [Fact]
    public void ProjectFilter_WithDeepMatch_PreservesAncestorsAndMarksContext()
    {
        var tree = WorkItemTree.Build([
            Item(1, null),
            Item(2, 1),
            Item(3, 2),
            Item(4, 3),
            Item(5, 4),
            Item(6, 2),
            Item(7, null)
        ]);

        var projection = tree.ProjectFilter(item => item.Id == Id(5));

        Assert.Equal([Id(1), Id(2), Id(3), Id(4), Id(5)], projection.Select(entry => entry.Item.Id));
        Assert.Equal([0, 1, 2, 3, 4], projection.Select(entry => entry.Depth));
        Assert.Equal(
            [false, false, false, false, true],
            projection.Select(entry => entry.IsDirectMatch));
    }

    [Fact]
    public void SummarizeProgress_WithMixedStatuses_ExcludesCancelledChildrenAndDescendants()
    {
        var tree = WorkItemTree.Build([
            Item(1, null),
            Item(2, 1, WorkItemStatus.Done),
            Item(3, 1, WorkItemStatus.Ready),
            Item(4, 1, WorkItemStatus.Backlog),
            Item(5, 1, WorkItemStatus.Cancelled),
            Item(6, 3, WorkItemStatus.InProgress),
            Item(7, 6, WorkItemStatus.Done),
            Item(8, 4, WorkItemStatus.Cancelled)
        ]);

        var progress = tree.SummarizeProgress(Id(1));

        Assert.Equal(3, progress.DirectChildren.TotalCount);
        Assert.Equal(1, progress.DirectChildren.CompletedCount);
        Assert.Equal(100m / 3, progress.DirectChildren.CompletionPercentage);
        Assert.Equal(5, progress.Descendants.TotalCount);
        Assert.Equal(2, progress.Descendants.CompletedCount);
        Assert.Equal(40m, progress.Descendants.CompletionPercentage);
    }

    [Fact]
    public void SummarizeProgress_WithOnlyCancelledDescendants_ReturnsZeroProgress()
    {
        var tree = WorkItemTree.Build([
            Item(1, null),
            Item(2, 1, WorkItemStatus.Cancelled),
            Item(3, 2, WorkItemStatus.Cancelled)
        ]);

        var progress = tree.SummarizeProgress(Id(1));

        Assert.Equal(0, progress.DirectChildren.TotalCount);
        Assert.Equal(0, progress.DirectChildren.CompletedCount);
        Assert.Equal(0m, progress.DirectChildren.CompletionPercentage);
        Assert.Equal(0, progress.Descendants.TotalCount);
        Assert.Equal(0, progress.Descendants.CompletedCount);
        Assert.Equal(0m, progress.Descendants.CompletionPercentage);
    }

    [Fact]
    public void SummarizeProgress_WithDoneParentAndBacklogChild_UsesChildStatusWithoutChangingParent()
    {
        var parent = Item(1, null, WorkItemStatus.Done);
        var tree = WorkItemTree.Build([
            parent,
            Item(2, 1, WorkItemStatus.Backlog)
        ]);

        var progress = tree.SummarizeProgress(parent.Id);

        Assert.Equal(WorkItemStatus.Done, parent.Status);
        Assert.Equal(1, progress.DirectChildren.TotalCount);
        Assert.Equal(0, progress.DirectChildren.CompletedCount);
        Assert.Equal(0m, progress.DirectChildren.CompletionPercentage);
        Assert.Equal(1, progress.Descendants.TotalCount);
        Assert.Equal(0, progress.Descendants.CompletedCount);
    }

    private static WorkItemReadModel Item(
        int id,
        int? parentId,
        WorkItemStatus status = WorkItemStatus.Backlog) => new(
        Id(id),
        parentId is { } parent ? Id(parent) : null,
        $"Item {id}",
        "",
        1,
        status,
        WorkItemKind.General,
        [],
        [],
        DateTimeOffset.UnixEpoch,
        null,
        null,
        0);

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
