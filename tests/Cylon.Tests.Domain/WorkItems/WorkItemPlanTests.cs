using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemPlanTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void CreateAndRehydrate_PreserveOptionalPlanIdentityAndEventSnapshot()
    {
        var planId = PlanId(1);
        var (item, events) = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), Context, planId).ToValueOrThrow();
        var created = Assert.IsType<WorkItemCreated>(Assert.Single(events));

        Assert.Equal(planId, item.PlanId);
        Assert.Equal(planId, created.PlanId);

        var rehydrated = WorkItem.New(item.Id, null, item.Title, item.Description, item.Version, item.Status,
            item.Kind, item.Dependencies, item.VerificationCriteria, item.CreatedAt, item.UpdatedAt,
            item.CurrentExecutionId, item.AttemptCount, item.PlanId).ToValueOrThrow();
        Assert.Equal(planId, rehydrated.PlanId);

        var unplanned = WorkItemMutations.Create(null, "Legacy", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), Context).ToValueOrThrow().Item1;
        Assert.Null(unplanned.PlanId);
        Assert.Null(Assert.IsType<WorkItemCreated>(
            Assert.Single(WorkItemMutations.Create(null, "Legacy 2", "Description", WorkItemKind.General,
                [], [], new WorkItemDependencyGraph([]), Context).ToValueOrThrow().Item2)).PlanId);
    }

    [Fact]
    public void WorkItemNew_RejectsEmptyPlanIdentity()
    {
        var result = WorkItem.New(ItemId(1), null, "Title", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], [], Context.Now, null, null, 0,
            new PlanId(Guid.Empty));

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
    }

    [Fact]
    public void DependencyGraph_RejectsCrossPlanEdgesAtEveryReachableDepth()
    {
        var first = NewItem(1, PlanId(1), [ItemId(2)]);
        var second = NewItem(2, PlanId(2));
        var graph = new WorkItemDependencyGraph([first, second]);

        Assert.True(graph.Validate(ItemId(3), [ItemId(1)], PlanId(1)).IsFailure);
    }

    [Fact]
    public void DependencyGraph_AllowsCrossTreeDependenciesWithinEqualPlans()
    {
        var rootOne = NewItem(1, PlanId(1));
        var rootTwo = NewItem(2, PlanId(1));
        var unplanned = NewItem(3, null);
        var graph = new WorkItemDependencyGraph([rootOne, rootTwo, unplanned]);

        Assert.True(graph.Validate(ItemId(4), [ItemId(1)], PlanId(1)).IsSuccess);
        Assert.True(graph.Validate(ItemId(5), [ItemId(3)]).IsSuccess);
    }

    [Fact]
    public void Hierarchy_RejectsCrossPlanContainmentAndDependencyEdges()
    {
        var parent = NewItem(1, PlanId(1));
        var childWithDifferentPlan = NewItem(2, PlanId(2), parentId: ItemId(1));
        Assert.True(WorkItemHierarchySnapshot.Create(
            [parent, childWithDifferentPlan], [ItemId(1), ItemId(2)]).IsFailure);

        var dependency = NewItem(3, PlanId(2));
        var dependent = NewItem(4, PlanId(1), [ItemId(3)]);
        Assert.True(WorkItemHierarchySnapshot.Create(
            [dependency, dependent], [ItemId(3), ItemId(4)]).IsFailure);
    }

    [Fact]
    public void CreationAndDependencyMutation_RejectCrossPlanTargetsAtomically()
    {
        var target = NewItem(1, PlanId(1));
        var graph = new WorkItemDependencyGraph([target]);
        var creation = WorkItemMutations.Create(null, "New", "Description", WorkItemKind.General,
            [target.Id], [], graph, Context, PlanId(2));
        Assert.True(creation.IsFailure);
        Assert.Null(creation.Value.Item1);
        Assert.Null(creation.Value.Item2);

        var dependent = NewItem(2, PlanId(1));
        var otherPlanTarget = NewItem(3, PlanId(2));
        var dependencyGraph = new WorkItemDependencyGraph([dependent, otherPlanTarget]);
        var before = JsonSerializer.Serialize(dependent);
        var mutation = dependent.SetDependencies([otherPlanTarget.Id], dependencyGraph, Context);
        Assert.True(mutation.IsFailure);
        Assert.Null(mutation.Value.Item1);
        Assert.Null(mutation.Value.Item2);
        Assert.Equal(before, JsonSerializer.Serialize(dependent));
    }

    [Fact]
    public void StartExecution_RejectsCrossPlanPrerequisiteSnapshotsAtomically()
    {
        var planA = PlanId(1);
        var item = NewItem(1, planA, [ItemId(2)], WorkItemStatus.Ready);
        var dependency = NewItem(2, PlanId(2), status: WorkItemStatus.Done);
        var actor = WorkActor.New(Context.ActorId, WorkActorKind.Human, "Executor", null, 1, true)
            .ToValueOrThrow();
        var before = JsonSerializer.Serialize(item);

        var result = item.StartExecution(actor, [dependency], null, null, Context);

        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Equal(before, JsonSerializer.Serialize(item));
    }

    [Fact]
    public void Decompose_InheritsPlanIdentityIntoNestedChildrenAndEvents()
    {
        var parent = NewItem(1, PlanId(1));
        var hierarchy = WorkItemHierarchySnapshot.Create([parent], [parent.Id]).ToValueOrThrow();
        WorkItemChildSpecification[] children =
        [
            new(ItemId(2), parent.Id, "Child", "Description", WorkItemKind.General, [], []),
            new(ItemId(3), ItemId(2), "Nested", "Description", WorkItemKind.General, [], [])
        ];

        var (_, created, events) = parent.Decompose(children, hierarchy, Context).ToValueOrThrow();

        Assert.All(created, item => Assert.Equal(parent.PlanId, item.PlanId));
        var decomposition = Assert.IsType<WorkItemDecomposed>(events[0]);
        Assert.All(decomposition.Children, item => Assert.Equal(parent.PlanId, item.PlanId));
        Assert.All(events.Skip(1).Cast<WorkItemCreated>(),
            createdEvent => Assert.Equal(parent.PlanId, createdEvent.PlanId));
    }

    [Fact]
    public void Decompose_RejectsHierarchyPlanMismatchWithoutChangingParent()
    {
        var parent = NewItem(1, PlanId(1));
        var mismatched = NewItem(1, PlanId(2));
        var hierarchy = WorkItemHierarchySnapshot.Create([mismatched], [mismatched.Id]).ToValueOrThrow();
        var child = new WorkItemChildSpecification(
            ItemId(2), parent.Id, "Child", "Description", WorkItemKind.General, [], []);
        var before = JsonSerializer.Serialize(parent);

        var result = parent.Decompose([child], hierarchy, Context);

        Assert.True(result.IsFailure);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Equal(before, JsonSerializer.Serialize(parent));
    }

    [Fact]
    public void RecoveryDecomposition_InheritsPlanIdentityIntoChildrenAndAuditSnapshots()
    {
        var planId = PlanId(1);
        var parent = WorkItem.New(ItemId(1), null, "Parent", "Description", 1,
            WorkItemStatus.Ready, WorkItemKind.General, [], [], Context.Now.AddDays(-1), null, null, 0,
            planId).ToValueOrThrow();
        var actor = WorkActor.New(Context.ActorId, WorkActorKind.Human, "Reviewer", null, 1, true)
            .ToValueOrThrow();
        var (_, execution, _) = parent.StartExecution(actor, [], null, null,
            Context with { Now = Context.Now.AddMinutes(-2) }).ToValueOrThrow();
        parent.CompleteExecution(execution, actor, WorkExecutionOutcome.Failed, "Failure",
            Context with { Now = Context.Now.AddMinutes(-1) }).ToValueOrThrow();
        var hierarchy = WorkItemHierarchySnapshot.Create([parent], [parent.Id]).ToValueOrThrow();
        var child = new WorkItemChildSpecification(
            ItemId(2), parent.Id, "Repair", "Description", WorkItemKind.General, [], []);

        var (_, _, children, events) = parent.ReviewFailedExecutionAndDecompose(
            execution, actor, "Cause", "Repair the cause", "The repair is known", true,
            [child], hierarchy, Context).ToValueOrThrow();

        Assert.Equal(planId, Assert.Single(children).PlanId);
        var decomposed = Assert.IsType<WorkItemDecomposed>(events[2]);
        Assert.Equal(planId, Assert.Single(decomposed.Children).PlanId);
        Assert.Equal(planId, Assert.IsType<WorkItemCreated>(events[3]).PlanId);
    }

    private static WorkItem NewItem(
        int id, PlanId? planId, WorkItemId[]? dependencies = null, WorkItemStatus status = WorkItemStatus.Backlog,
        WorkItemId? parentId = null) =>
        WorkItem.New(ItemId(id), parentId, "Title", "Description", 1, status,
            WorkItemKind.General, dependencies ?? [], [], Context.Now, null, null, 0, planId).ToValueOrThrow();

    private static PlanId PlanId(int value) => new(Guid.Parse(
        $"00000000-0000-0000-0000-{value:000000000000}"));

    private static WorkItemId ItemId(int value) => new(Guid.Parse(
        $"10000000-0000-0000-0000-{value:000000000000}"));
}
