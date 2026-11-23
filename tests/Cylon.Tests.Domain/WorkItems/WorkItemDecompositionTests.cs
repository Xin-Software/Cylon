using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using System.Text.Json;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemDecompositionTests
{
    private static readonly MutationContext Context = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(WorkItemStatus.InProgress)]
    [InlineData(WorkItemStatus.AwaitingReview)]
    public void ContentEdits_RejectExecutionAndPendingReviewWithoutChanges(WorkItemStatus status)
    {
        var parent = Item(1, status: status);
        var before = JsonSerializer.Serialize(parent);
        var graph = new WorkItemDependencyGraph([parent]);

        Assert.True(parent.SetTitle("Changed", Context).IsFailure);
        Assert.True(parent.SetDescription("Changed", Context).IsFailure);
        Assert.True(parent.SetKind(WorkItemKind.Design, Context).IsFailure);
        Assert.True(parent.SetDependencies([], graph, Context).IsFailure);
        Assert.True(parent.SetVerificationCriteria([], Context).IsFailure);
        Assert.True(parent.SetTitle(parent.Title, Context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(parent));
    }

    [Fact]
    public void Decompose_CreatesNestedBacklogChildrenWithRichImmutableEvents()
    {
        var parent = Item(1, difficulty: WorkItemDifficulty.VeryHigh);
        var hierarchy = Hierarchy(parent);
        WorkItemChildSpecification[] specifications =
        [
            Child(2, 1) with { Difficulty = WorkItemDifficulty.Low },
            Child(3, 2, [Id(4)]) with { Difficulty = WorkItemDifficulty.Medium },
            Child(4, 1)
        ];
        var before = JsonSerializer.Serialize(parent);

        var (returned, children, events) = parent.Decompose(specifications, hierarchy, Context).ToValueOrThrow();

        Assert.Same(parent, returned);
        Assert.Equal(WorkItemStatus.Backlog, parent.Status);
        Assert.Equal(WorkItemDifficulty.VeryHigh, parent.Difficulty);
        Assert.Equal([WorkItemDifficulty.Low, WorkItemDifficulty.Medium, null],
            children.Select(child => child.Difficulty));
        Assert.Equal("Title", parent.Title);
        Assert.Equal("Description", parent.Description);
        Assert.Empty(parent.Dependencies);
        Assert.Equal(2, parent.Version);
        Assert.Equal(Context.Now, parent.UpdatedAt);
        Assert.Equal([Id(2), Id(3), Id(4)], children.Select(child => child.Id));
        Assert.Equal(Id(2), children[1].ParentId);
        Assert.Equal([Id(4)], children[1].Dependencies);
        Assert.All(children, child =>
        {
            Assert.Equal(WorkItemStatus.Backlog, child.Status);
            Assert.Equal(1, child.Version);
            Assert.Equal(Context.Now, child.CreatedAt);
            Assert.Null(child.UpdatedAt);
            Assert.Null(child.CurrentExecutionId);
            Assert.Equal(0, child.AttemptCount);
        });
        Assert.Equal(4, events.Length);
        var decomposed = Assert.IsType<WorkItemDecomposed>(events[0]);
        Assert.Equal(parent.Id.Value, decomposed.AggregateId);
        Assert.Equal(parent.Version, decomposed.Version);
        Assert.Equal(3, decomposed.Children.Length);
        Assert.Equal(Id(2), decomposed.Children[1].ParentId);
        Assert.Equal("Child 3", decomposed.Children[1].Title);
        Assert.All(events.Cast<WorkDomainEvent>(), domainEvent =>
        {
            Assert.Equal(Context.ActorId, domainEvent.ActorId);
            Assert.Equal(Context.Now, domainEvent.OccurredAtUtc);
        });
        Assert.All(events.Skip(1), domainEvent => Assert.IsType<WorkItemCreated>(domainEvent));

        var eventBefore = JsonSerializer.Serialize(decomposed);
        specifications[1].Dependencies[0] = Id(99);
        decomposed.Children[0] = decomposed.Children[1];
        decomposed.Children[1].Dependencies[0] = Id(99);
        children[1].SetTitle("Changed", Context).ToValueOrThrow();
        Assert.Equal(eventBefore, JsonSerializer.Serialize(decomposed));
        Assert.NotEqual(before, JsonSerializer.Serialize(parent));
    }

    [Theory]
    [InlineData(WorkItemStatus.Done)]
    [InlineData(WorkItemStatus.Cancelled)]
    [InlineData(WorkItemStatus.InProgress)]
    [InlineData(WorkItemStatus.AwaitingReview)]
    public void Decompose_RejectsTerminalOrExecutingParentWithoutStateOrEvents(WorkItemStatus status)
    {
        var parent = Item(1, status: status);
        AssertDecompositionFailure(parent, [Child(2, 1)], Hierarchy(parent));
    }

    [Fact]
    public void Decompose_RejectsInvalidFinalChildWithoutPartialParentChanges()
    {
        var parent = Item(1);
        AssertDecompositionFailure(parent, [Child(2, 1), Child(3, 1) with { Title = "" }], Hierarchy(parent));
        AssertDecompositionFailure(parent, [Child(2, 1), Child(2, 1)], Hierarchy(parent));
        AssertDecompositionFailure(parent, [Child(1, 1)], Hierarchy(parent));
        AssertDecompositionFailure(parent, [], Hierarchy(parent));
        AssertDecompositionFailure(parent, null!, Hierarchy(parent));
        AssertDecompositionFailure(parent, [Child(2, 1)], null!);
    }

    [Fact]
    public void Decompose_RejectsMissingParentsCyclesAndChildrenOutsideTargetTree()
    {
        var parent = Item(1);
        var otherRoot = Item(9);
        var hierarchy = Hierarchy(parent, otherRoot);
        AssertDecompositionFailure(parent, [Child(2, 99)], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 3), Child(3, 2)], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 9)], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 2)], hierarchy);
    }

    [Fact]
    public void Decompose_RejectsMissingDependenciesExplicitCyclesAndContainmentDeadlocks()
    {
        var parent = Item(1);
        var other = Item(9, dependencies: [parent.Id]);
        var hierarchy = Hierarchy(parent, other);
        AssertDecompositionFailure(parent, [Child(2, 1, [Id(99)])], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 1, [Id(3)]), Child(3, 1, [Id(2)])], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 1, [Id(1)])], hierarchy);
        AssertDecompositionFailure(parent, [Child(2, 1, [Id(9)])], hierarchy);
    }

    [Fact]
    public void Decompose_AllowsCrossBranchPrerequisitesAndParentExecution()
    {
        var parent = Item(1);
        var otherRoot = Item(9);
        var otherChild = Item(10, Id(9));
        var (item, children, _) = parent.Decompose([Child(2, 1, [Id(10)])],
            Hierarchy(parent, otherRoot, otherChild), Context).ToValueOrThrow();

        Assert.Equal(Id(1), children[0].ParentId);
        Assert.Equal([Id(10)], children[0].Dependencies);
        item.MarkReady(Context).ToValueOrThrow();
        var actor = WorkActor.New(Context.ActorId, WorkActorKind.Human, "Executor", null, 1, true).ToValueOrThrow();
        Assert.True(item.StartExecution(actor, [], null, null, Context).IsSuccess);
    }

    [Fact]
    public void Hierarchy_RequiresExactAuthoritativeInventoryAndCompleteValidParentAndDependencyData()
    {
        var parent = Item(1);
        var child = Item(2, parent.Id);
        Assert.True(WorkItemHierarchySnapshot.Create([parent], [Id(1), Id(2)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([parent, child], [Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([parent, parent], [Id(1), Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([parent], [Id(1), Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create(null!, [Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([parent], null!).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([null!], [Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([child], [Id(2)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([Item(1, Id(2)), Item(2, Id(1))], [Id(1), Id(2)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([Item(1, dependencies: [Id(2)])], [Id(1)]).IsFailure);
        Assert.True(WorkItemHierarchySnapshot.Create([Item(1, dependencies: [Id(2)]),
            Item(2, dependencies: [Id(1)])], [Id(1), Id(2)]).IsFailure);
    }

    [Fact]
    public void Hierarchy_SeparatesDependencyCyclesFromClosureDeadlocksAndExemptsCancelledChildren()
    {
        var parent = Item(1);
        var openChild = Item(2, parent.Id, dependencies: [parent.Id]);
        Assert.True(WorkItemHierarchySnapshot.Create([parent, openChild], [Id(1), Id(2)]).IsFailure);
        var cancelledChild = Item(2, parent.Id, WorkItemStatus.Cancelled, [parent.Id]);
        Assert.True(WorkItemHierarchySnapshot.Create([parent, cancelledChild], [Id(1), Id(2)]).IsSuccess);
        var dependentParent = Item(1, dependencies: [Id(2)]);
        Assert.True(WorkItemHierarchySnapshot.Create([dependentParent, cancelledChild], [Id(1), Id(2)]).IsFailure);
    }

    [Fact]
    public void HierarchyDependencies_AllowParentToChildAndRejectChildToParentWithoutChanges()
    {
        var parent = Item(1);
        var child = Item(2, parent.Id);
        var hierarchy = Hierarchy(parent, child);
        parent.SetDependencies([child.Id], hierarchy, Context).ToValueOrThrow();
        Assert.Equal([child.Id], parent.Dependencies);
        var before = JsonSerializer.Serialize(child);
        Assert.True(child.SetDependencies([parent.Id], Hierarchy(parent, child), Context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(child));
    }

    [Fact]
    public void Decompose_RejectsStaleOrMissingParentAndVersionOverflowWithoutChanges()
    {
        var parent = Item(1);
        var snapshot = Hierarchy(parent);
        parent.SetTitle("Changed", Context).ToValueOrThrow();
        AssertDecompositionFailure(parent, [Child(2, 1)], snapshot);
        AssertDecompositionFailure(parent, [Child(2, 1)], Hierarchy(Item(9)));
        var overflow = Item(1, version: int.MaxValue);
        AssertDecompositionFailure(overflow, [Child(2, 1)], Hierarchy(overflow));
        var contextBefore = JsonSerializer.Serialize(parent);
        Assert.True(parent.Decompose([Child(2, 1)], Hierarchy(parent),
            Context with { Now = Context.Now.AddDays(-2) }).IsFailure);
        Assert.Equal(contextBefore, JsonSerializer.Serialize(parent));
    }

    [Fact]
    public void Hierarchy_SnapshotsInputItemsAndRejectsChangesWithinTheSameVersion()
    {
        var parent = Item(1);
        var child = Item(2, parent.Id, WorkItemStatus.Done);
        WorkItem[] supplied = [parent, child];
        WorkItemId[] inventory = [parent.Id, child.Id];
        var hierarchy = WorkItemHierarchySnapshot.Create(supplied, inventory).ToValueOrThrow();
        supplied[1] = Item(2, parent.Id);
        inventory[1] = Id(99);
        Assert.True(hierarchy.ValidateCompletion(parent).IsSuccess);

        parent.SetTitle("First change", Context).ToValueOrThrow();
        var version = parent.Version;
        hierarchy = Hierarchy(parent, child);
        parent.SetDescription("Second change", Context).ToValueOrThrow();
        Assert.Equal(version, parent.Version);
        Assert.True(hierarchy.ValidateCompletion(parent).IsFailure);
    }

    [Fact]
    public void Hierarchy_RejectsTransitiveCrossBranchClosureDeadlocks()
    {
        var root = Item(1);
        var child = Item(2, root.Id, dependencies: [Id(4)]);
        var otherRoot = Item(3, dependencies: [Id(1)]);
        var otherChild = Item(4, otherRoot.Id, dependencies: [Id(3)]);
        var result = WorkItemHierarchySnapshot.Create([root, child, otherRoot, otherChild],
            [Id(1), Id(2), Id(3), Id(4)]);
        Assert.True(result.IsFailure);
        Assert.Contains("Completion wait cycle", Assert.IsType<ValidationError>(result.Error).Message);
    }

    [Fact]
    public void Hierarchy_RejectsNestedClosureDeadlocksBelowDoneChildren()
    {
        var parent = Item(1);
        var child = Item(2, parent.Id, WorkItemStatus.Done);
        var grandchild = Item(3, child.Id, dependencies: [parent.Id]);
        Assert.True(WorkItemHierarchySnapshot.Create([parent, child, grandchild],
            [parent.Id, child.Id, grandchild.Id]).IsFailure);
    }

    [Fact]
    public void Decompose_CanAppendAnotherNestedBatchWithoutEditingExistingChildren()
    {
        var parent = Item(1);
        var first = parent.Decompose([Child(2, 1)], Hierarchy(parent), Context).ToValueOrThrow().Item2;
        var before = JsonSerializer.Serialize(first[0]);
        var result = parent.Decompose([Child(3, 1), Child(4, 3, [Id(2)])], Hierarchy(parent, first[0]),
            Context).ToValueOrThrow();
        Assert.Equal(2, result.Item2.Length);
        Assert.Equal(before, JsonSerializer.Serialize(first[0]));
        AssertDecompositionFailure(parent, [Child(2, 1)], Hierarchy(parent, first[0], result.Item2[0], result.Item2[1]));
    }

    [Fact]
    public void Hierarchy_ValidatesDeepTreesWithoutRecursiveTraversal()
    {
        var items = Enumerable.Range(1, 10000)
            .Select(id => Item(id, id == 1 ? null : Id(id - 1), WorkItemStatus.Done)).ToArray();
        Assert.True(Hierarchy(items).ValidateCompletion(items[0]).IsSuccess);
    }

    private static WorkItemHierarchySnapshot Hierarchy(params WorkItem[] items) =>
        WorkItemHierarchySnapshot.Create(items, items.Select(item => item.Id)).ToValueOrThrow();

    private static WorkItemChildSpecification Child(int id, int parent, WorkItemId[]? dependencies = null) =>
        new(Id(id), Id(parent), $"Child {id}", "Child description", WorkItemKind.Implementation,
            dependencies ?? [], []);

    private static void AssertDecompositionFailure(WorkItem parent, WorkItemChildSpecification[] children,
        WorkItemHierarchySnapshot hierarchy)
    {
        var before = JsonSerializer.Serialize(parent);
        var result = parent.Decompose(children, hierarchy, Context);
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Equal(before, JsonSerializer.Serialize(parent));
    }

    private static WorkItemId Id(int value) => new(new Guid(value, 0, 0, new byte[8]));

    private static WorkItem Item(int id, WorkItemId? parent = null,
        WorkItemStatus status = WorkItemStatus.Backlog, WorkItemId[]? dependencies = null, int version = 1,
        WorkItemDifficulty? difficulty = null) =>
        WorkItem.New(Id(id), parent, "Title", "Description", version, status, WorkItemKind.General,
            dependencies ?? [], [], Context.Now.AddDays(-1), null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                ? new WorkExecutionId(Guid.NewGuid()) : null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? 1 : 0,
            difficulty: difficulty).ToValueOrThrow();
}
