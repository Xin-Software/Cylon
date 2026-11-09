using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemDependencyGraphTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Validate_PublicGraphCheckUsesProposedEdgesAndReportsMissingTargets()
    {
        var graph = new WorkItemDependencyGraph([Item(1, [Id(2)]), Item(2, [Id(1)]), Item(3)]);
        Assert.True(graph.Validate(Id(1), [Id(3)]).IsSuccess);
        var failure = graph.Validate(Id(1), [Id(4)]);
        Assert.True(failure.IsFailure);
        Assert.Contains(Id(4).Value.ToString(), Assert.IsType<ValidationError>(failure.Error).Message);
        Assert.True(graph.Validate(Id(1), [Id(2)]).IsFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingTargets_RejectCreationAndEditsWithoutStateOrEvents(bool transitive)
    {
        var item = Item(1);
        var graph = new WorkItemDependencyGraph(transitive ? [Item(2, [Id(3)])] : []);
        var result = item.SetDependencies([Id(2)], graph, Context);
        AssertFailure(result, item);
        Assert.Contains(Id(transitive ? 3 : 2).Value.ToString(), Assert.IsType<ValidationError>(result.Error).Message);

        var creation = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [Id(2)], [], graph, Context);
        Assert.True(creation.IsFailure);
        Assert.Null(creation.Value.Item1);
        Assert.Null(creation.Value.Item2);
    }

    [Fact]
    public void TransitiveCycle_RejectsEditAndIdentifiesCycleIds()
    {
        var item = Item(1);
        var graph = new WorkItemDependencyGraph([item, Item(2, [Id(3)]), Item(3, [Id(1)])]);
        var result = item.SetDependencies([Id(2)], graph, Context);
        AssertFailure(result, item);
        foreach (var id in new[] { Id(1), Id(2), Id(3) })
            Assert.Contains(id.Value.ToString(), Assert.IsType<ValidationError>(result.Error).Message);
    }

    [Fact]
    public void ReachableCycleNotContainingTarget_RejectsCreationAndEdit()
    {
        var item = Item(1);
        var graph = new WorkItemDependencyGraph([Item(2, [Id(3)]), Item(3, [Id(2)])]);
        AssertFailure(item.SetDependencies([Id(2)], graph, Context), item);
        var result = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [Id(2)], [], graph, Context);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Contains(Id(2).Value.ToString(), Assert.IsType<ValidationError>(result.Error).Message);
        Assert.Contains(Id(3).Value.ToString(), Assert.IsType<ValidationError>(result.Error).Message);
    }

    [Fact]
    public void CrossTreeDiamond_AcceptsCreationAndEditWithoutChangingParent()
    {
        var item = Item(1);
        var graph = new WorkItemDependencyGraph(
            [Item(2, [Id(4)], Id(20)), Item(3, [Id(4)], Id(30)), Item(4, parent: Id(40))]);
        var result = item.SetDependencies([Id(2), Id(3)], graph, Context);
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(Id(100), item.ParentId);
        Assert.Equal(new[] { Id(2), Id(3) }, item.Dependencies);
        Assert.Single(result.Value.Item2);

        var creation = WorkItemMutations.Create(Id(200), "Title", "Description", WorkItemKind.General,
            [Id(2), Id(3)], [], graph, Context).ToValueOrThrow();
        Assert.Equal(Id(200), creation.Item1.ParentId);
        Assert.Equal(new[] { Id(2), Id(3) }, creation.Item1.Dependencies);
    }

    [Fact]
    public void UnreachableCyclicAndIncompleteComponents_DoNotRejectValidChanges()
    {
        var item = Item(1);
        var graph = new WorkItemDependencyGraph(
            [Item(2), Item(3, [Id(4)]), Item(4, [Id(3)]), Item(5, [Id(6)])]);
        Assert.True(item.SetDependencies([Id(2)], graph, Context).IsSuccess);
        Assert.True(WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [Id(2)], [], graph, Context).IsSuccess);
    }

    [Fact]
    public void ReplacingOldEdges_CanRepairAnExistingCycle()
    {
        var item = Item(1, [Id(2)]);
        var graph = new WorkItemDependencyGraph([item, Item(2, [Id(1)]), Item(3)]);
        Assert.True(item.SetDependencies([Id(3)], graph, Context).IsSuccess);
        Assert.Equal(new[] { Id(3) }, item.Dependencies);
    }

    [Fact]
    public void UnchangedDependencies_StillRequireCompleteValidGraph()
    {
        var item = Item(1, [Id(2)]);
        var result = item.SetDependencies(item.Dependencies, new WorkItemDependencyGraph([]), Context);
        Assert.True(result.IsFailure);
        Assert.Equal(new[] { Id(2) }, item.Dependencies);
        Assert.Equal(1, item.Version);
        Assert.Null(item.UpdatedAt);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void FailedReplacement_PreservesExistingEdgesAndState()
    {
        var item = Item(1, [Id(2)]);
        var graph = new WorkItemDependencyGraph([item, Item(2), Item(3, [Id(1)])]);
        var result = item.SetDependencies([Id(3)], graph, Context);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Equal(new[] { Id(2) }, item.Dependencies);
        Assert.Equal(Id(100), item.ParentId);
        Assert.Equal(1, item.Version);
        Assert.Null(item.UpdatedAt);
    }

    [Fact]
    public void DeepReachableGraph_DoesNotRequireRecursiveCalls()
    {
        var graph = new WorkItemDependencyGraph(Enumerable.Range(2, 10000)
            .Select(id => Item(id, id == 10001 ? [] : [Id(id + 1)])));
        var item = Item(1);
        Assert.True(item.SetDependencies([Id(2)], graph, Context).IsSuccess);
    }

    [Fact]
    public void NullGraph_DoesNotSilentlyAllowCreationOrEdit()
    {
        var item = Item(1);
        AssertFailure(item.SetDependencies([], (WorkItemDependencyGraph)null!, Context), item);
        var result = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [], null!, Context);
        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item2);
    }

    [Fact]
    public void GraphSnapshot_DoesNotExposeOrRetainMutableAggregateCollections()
    {
        var dependency = Item(2);
        WorkItem[] items = [dependency, Item(3)];
        var graph = new WorkItemDependencyGraph(items);
        items[0] = Item(2, [Id(9)]);
        Assert.True(dependency.SetDependencies([Id(9)],
            new WorkItemDependencyGraph([Item(9)]), Context).IsSuccess);
        var item = Item(1);
        Assert.True(item.SetDependencies([Id(2)], graph, Context).IsSuccess);
        item.Dependencies[0] = Id(9);
        Assert.Equal(Id(2), Assert.Single(item.Dependencies));
    }

    private static WorkItemId Id(int value) => new(new Guid(value, 0, 0, new byte[8]));

    private static WorkItem Item(int id, WorkItemId[]? dependencies = null, WorkItemId? parent = null) =>
        WorkItem.New(Id(id), parent ?? Id(100), "Title", "Description", 1, WorkItemStatus.Backlog,
            WorkItemKind.General, dependencies ?? [], [], Context.Now.AddDays(-1), null, null, 0).ToValueOrThrow();

    private static void AssertFailure(
        Result<(WorkItem, Xin.Libs.Framework.Event[])> result, WorkItem item)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Empty(item.Dependencies);
        Assert.Equal("Title", item.Title);
        Assert.Equal("Description", item.Description);
        Assert.Equal(WorkItemStatus.Backlog, item.Status);
        Assert.Equal(WorkItemKind.General, item.Kind);
        Assert.Equal(Id(100), item.ParentId);
        Assert.Equal(1, item.Version);
        Assert.Null(item.UpdatedAt);
    }
}
