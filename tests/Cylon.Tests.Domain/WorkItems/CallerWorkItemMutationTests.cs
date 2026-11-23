using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public sealed class CallerWorkItemMutationTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void CreateAndOrdinaryMutations_RecordCallerAttribution(AttributionKind kind)
    {
        var context = CallerContext(kind);
        var dependency = NewItem(2, Now.AddDays(-1));
        var created = WorkItemMutations.Create(null, "Title", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([dependency]), context,
            difficulty: WorkItemDifficulty.Low).ToValueOrThrow();
        var item = created.Item1;

        AssertCallerEvent(Assert.IsType<WorkItemCreated>(Assert.Single(created.Item2)), context);

        var titleEvent = Assert.IsType<WorkItemTitleChanged>(
            Assert.Single(item.SetTitle("Updated title", context).ToValueOrThrow().Item2));
        AssertCallerEvent(titleEvent, context);

        var descriptionEvent = Assert.IsType<WorkItemDescriptionChanged>(
            Assert.Single(item.SetDescription("Updated description", context).ToValueOrThrow().Item2));
        AssertCallerEvent(descriptionEvent, context);

        var kindEvent = Assert.IsType<WorkItemKindChanged>(
            Assert.Single(item.SetKind(WorkItemKind.Design, context).ToValueOrThrow().Item2));
        AssertCallerEvent(kindEvent, context);

        var dependenciesEvent = Assert.IsType<WorkItemDependenciesChanged>(
            Assert.Single(item.SetDependencies([dependency.Id],
                new WorkItemDependencyGraph([item, dependency]), context).ToValueOrThrow().Item2));
        AssertCallerEvent(dependenciesEvent, context);

        var criteria = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.Parse("00000000-0000-0000-0000-000000000003")),
            Description = "Check the result",
            VerificationMethod = VerificationMethod.Automated,
            VerificationHint = "Run the test."
        };
        var criteriaEvent = Assert.IsType<WorkItemVerificationCriteriaChanged>(
            Assert.Single(item.SetVerificationCriteria([criteria], context).ToValueOrThrow().Item2));
        AssertCallerEvent(criteriaEvent, context);

        var readyEvent = Assert.IsType<WorkItemMarkedReady>(
            Assert.Single(item.MarkReady(context).ToValueOrThrow().Item2));
        AssertCallerEvent(readyEvent, context);
        Assert.Equal(WorkItemStatus.Ready, item.Status);
        Assert.Equal(Now, item.UpdatedAt);
        Assert.Equal(2, item.Version);

        var noOp = item.SetTitle(item.Title, context).ToValueOrThrow();
        Assert.Same(item, noOp.Item1);
        Assert.Empty(noOp.Item2);
        Assert.Equal(Now, item.UpdatedAt);
        Assert.Equal(2, item.Version);
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void UnblockAndCancel_RecordCallerAttribution(AttributionKind kind)
    {
        var context = CallerContext(kind);
        var blocked = NewItem(1, Now.AddDays(-1), WorkItemStatus.Blocked);

        var unblocked = Assert.IsType<WorkItemUnblocked>(
            Assert.Single(blocked.Unblock(context).ToValueOrThrow().Item2));
        AssertCallerEvent(unblocked, context);
        Assert.Equal(WorkItemStatus.Ready, blocked.Status);
        Assert.Equal(Now, blocked.UpdatedAt);
        Assert.Equal(2, blocked.Version);

        var unblockNoOp = blocked.Unblock(context).ToValueOrThrow();
        Assert.Same(blocked, unblockNoOp.Item1);
        Assert.Empty(unblockNoOp.Item2);
        Assert.Equal(Now, blocked.UpdatedAt);
        Assert.Equal(2, blocked.Version);

        var backlog = NewItem(2, Now.AddDays(-1));
        var cancelled = Assert.IsType<WorkItemCancelled>(
            Assert.Single(backlog.Cancel("No longer needed", context).ToValueOrThrow().Item2));
        AssertCallerEvent(cancelled, context);
        Assert.Equal(WorkItemStatus.Cancelled, backlog.Status);
        Assert.Equal(Now, backlog.UpdatedAt);
        Assert.Equal(2, backlog.Version);
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void Decompose_RecordsCallerAttributionAndPreservesHierarchyGuards(AttributionKind kind)
    {
        var context = CallerContext(kind);
        var parent = NewItem(1, Now.AddDays(-1));
        var hierarchy = WorkItemHierarchySnapshot.Create([parent], [parent.Id]).ToValueOrThrow();
        var childId = new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var child = new WorkItemChildSpecification(childId, parent.Id, "Child", "Description",
            WorkItemKind.Implementation, [], [], WorkItemDifficulty.Low);

        var result = parent.Decompose([child], hierarchy, context).ToValueOrThrow();

        Assert.Equal(2, result.Item3.Length);
        Assert.All(result.Item3.Cast<WorkDomainEvent>(), domainEvent => AssertCallerEvent(domainEvent, context));
        Assert.Equal(Now, parent.UpdatedAt);
        Assert.Equal(2, parent.Version);
        Assert.Equal(Now, Assert.Single(result.Item2).CreatedAt);

        var before = JsonSerializer.Serialize(parent);
        var failed = parent.Decompose([child with { Id = new WorkItemId(Guid.Parse(
            "00000000-0000-0000-0000-000000000003")) }], hierarchy, context);

        Assert.True(failed.IsFailure);
        Assert.Null(failed.Value.Item1);
        Assert.Null(failed.Value.Item2);
        Assert.Null(failed.Value.Item3);
        Assert.Equal(before, JsonSerializer.Serialize(parent));
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void CallerMutations_KeepGraphAndTimeFailuresAtomic(AttributionKind kind)
    {
        var context = CallerContext(kind);
        var item = NewItem(1, Now.AddDays(-1));
        var before = JsonSerializer.Serialize(item);
        var missingDependency = new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000009"));

        var graphFailure = item.SetDependencies([missingDependency],
            new WorkItemDependencyGraph([item]), context);
        var timeFailure = item.SetTitle("Changed", context with { Now = Now.AddDays(-2) });

        Assert.True(graphFailure.IsFailure);
        Assert.Null(graphFailure.Value.Item1);
        Assert.Null(graphFailure.Value.Item2);
        Assert.True(timeFailure.IsFailure);
        Assert.Null(timeFailure.Value.Item1);
        Assert.Null(timeFailure.Value.Item2);
        Assert.Equal(before, JsonSerializer.Serialize(item));

        var terminal = NewItem(3, Now.AddDays(-1), WorkItemStatus.Done);
        var terminalBefore = JsonSerializer.Serialize(terminal);
        Assert.True(terminal.SetTitle("Changed", context).IsFailure);
        Assert.Equal(terminalBefore, JsonSerializer.Serialize(terminal));

        var active = NewItem(4, Now.AddDays(-1), WorkItemStatus.InProgress);
        var activeBefore = JsonSerializer.Serialize(active);
        Assert.True(active.SetTitle("Changed", context).IsFailure);
        Assert.True(active.Cancel("No longer needed", context).IsFailure);
        Assert.Equal(activeBefore, JsonSerializer.Serialize(active));
    }

    private static MutationContext CallerContext(AttributionKind kind) =>
        MutationContext.ForCaller(
            CallerAttribution.CreateCaller(kind, "caller label").ToValueOrThrow(), Now);

    private static WorkItem NewItem(int id, DateTimeOffset createdAt,
        WorkItemStatus status = WorkItemStatus.Backlog) =>
        WorkItem.New(
            new WorkItemId(new Guid(id, 0, 0, new byte[8])),
            null,
            "Title",
            "Description",
            1,
            status,
            WorkItemKind.General,
            [],
            [],
            createdAt,
            null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                ? new WorkExecutionId(Guid.NewGuid())
                : null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? 1 : 0).ToValueOrThrow();

    private static void AssertCallerEvent(WorkDomainEvent domainEvent, MutationContext context)
    {
        Assert.Null(domainEvent.ActorId);
        Assert.Equal(context.Attribution, domainEvent.Attribution);
        Assert.Equal(context.Now, domainEvent.OccurredAtUtc);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(domainEvent));
        Assert.True(json.RootElement.TryGetProperty("Attribution", out var serializedAttribution));
        Assert.Equal(JsonSerializer.Serialize(context.Attribution), serializedAttribution.GetRawText());
        Assert.False(json.RootElement.TryGetProperty("ActorId", out _));
    }
}
