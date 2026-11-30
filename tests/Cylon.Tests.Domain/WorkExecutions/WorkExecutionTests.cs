using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using System.Text.Json;

namespace Cylon.Tests.Domain.WorkExecutions;

public class WorkExecutionTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(WorkItemStatus.Ready, 0)]
    [InlineData(WorkItemStatus.Rejected, 2)]
    public void StartExecution_RecordsAttemptAndBothAuditEvents(WorkItemStatus status, int attempts)
    {
        var item = Item(status: status, attempts: attempts);
        var actor = Actor();

        var (returnedItem, execution, events) = item.StartExecution(actor, [], null, null, Context)
            .ToValueOrThrow();

        Assert.Same(item, returnedItem);
        Assert.Equal(WorkItemStatus.InProgress, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
        Assert.Equal(attempts + 1, item.AttemptCount);
        Assert.Equal(2, item.Version);
        Assert.Equal(Context.Now, item.UpdatedAt);
        Assert.Equal(item.Id, execution.WorkItemId);
        Assert.Equal(actor.Id, execution.ExecutorId);
        Assert.Equal(actor.Kind, execution.ExecutorKind);
        Assert.Equal(item.AttemptCount, execution.AttemptNumber);
        Assert.Equal(Context.Now, execution.StartedAt);
        Assert.Null(execution.CompletedAt);
        Assert.Null(execution.Outcome);
        Assert.Null(execution.Summary);
        Assert.Null(execution.Provider);
        Assert.Null(execution.Model);
        Assert.Equal(1, execution.Version);
        var started = Assert.IsType<WorkExecutionStarted>(events[0]);
        AssertAudit(started, execution.Id.Value, nameof(WorkExecution), execution.Version, Context);
        Assert.Equal(execution.WorkItemId, started.WorkItemId);
        Assert.Equal(execution.ExecutorId, started.ExecutorId);
        Assert.Equal(execution.AttemptNumber, started.AttemptNumber);
        var itemStarted = Assert.IsType<WorkItemExecutionStarted>(events[1]);
        AssertAudit(itemStarted, item.Id.Value, nameof(WorkItem), item.Version, Context);
        Assert.Equal(status, itemStarted.OldStatus);
        Assert.Equal(WorkItemStatus.InProgress, itemStarted.NewStatus);
        Assert.Equal(execution.Id, itemStarted.ExecutionId);
        Assert.Equal(actor.Id, itemStarted.ExecutorId);
        Assert.Equal(item.AttemptCount, itemStarted.AttemptNumber);
        Assert.Equal(2, events.Length);
    }

    [Fact]
    public void StartExecution_RequiresExactDeclaredDoneDependenciesAcrossTrees()
    {
        var dependency = Item(status: WorkItemStatus.Done, id: 2);
        var item = Item(dependencies: [dependency.Id]);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, Context), item);
        AssertStartFailed(item.StartExecution(Actor(), [Item(id: 3)], null, null, Context), item);
        AssertStartFailed(item.StartExecution(Actor(), [Item(id: 2)], null, null, Context), item);
        AssertStartFailed(item.StartExecution(Actor(), [dependency, dependency], null, null, Context), item);

        Assert.True(item.StartExecution(Actor(), [dependency], null, null, Context).IsSuccess);
    }

    [Theory]
    [InlineData(null, "model")]
    [InlineData("", "model")]
    [InlineData(" ", "model")]
    [InlineData("provider", null)]
    [InlineData("provider", "")]
    [InlineData("provider", " ")]
    public void AgentStart_RequiresActualProviderAndModel(string? provider, string? model)
    {
        var item = Item();
        AssertStartFailed(item.StartExecution(Actor(WorkActorKind.Agent), [], provider, model, Context), item);
    }

    [Fact]
    public void AgentStart_SnapshotsActualMetadataAfterActorAndProfileChanges()
    {
        var profile = AgentProfile.New(new AgentProfileId(Guid.NewGuid()), "Profile", "default-provider",
            "default-model").ToValueOrThrow();
        var actor = WorkActor.New(Context.ActorId, WorkActorKind.Agent, "Agent", profile.Id, 1, true)
            .ToValueOrThrow();
        var (item, execution, events) = Item().StartExecution(actor, [], "actual-provider", "actual-model", Context)
            .ToValueOrThrow();
        actor.Deactivate(Context).ToValueOrThrow();
        profile = AgentProfile.New(profile.Id, "Changed profile", "changed-provider", "changed-model")
            .ToValueOrThrow();

        var started = Assert.IsType<WorkExecutionStarted>(events[0]);
        Assert.Equal("actual-provider", execution.Provider);
        Assert.Equal("actual-model", execution.Model);
        Assert.Equal("actual-provider", started.Provider);
        Assert.Equal("actual-model", started.Model);
        Assert.Equal(WorkActorKind.Agent, started.ExecutorKind);
        Assert.Equal(execution.StartedAt, started.StartedAt);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
    }

    [Fact]
    public void StartExecution_RejectsHumanAgentMetadataInactiveAndWrongActors()
    {
        var item = Item();
        AssertStartFailed(item.StartExecution(Actor(), [], "provider", "model", Context), item);
        var actor = Actor();
        actor.Deactivate(Context).ToValueOrThrow();
        AssertStartFailed(item.StartExecution(actor, [], null, null, Context), item);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null,
            Context with { ActorId = new WorkActorId(Guid.NewGuid()) }), item);
    }

    [Theory]
    [InlineData(WorkItemStatus.Backlog)]
    [InlineData(WorkItemStatus.Blocked)]
    [InlineData(WorkItemStatus.Done)]
    [InlineData(WorkItemStatus.Cancelled)]
    [InlineData(WorkItemStatus.InProgress)]
    [InlineData(WorkItemStatus.AwaitingReview)]
    public void StartExecution_RejectsOtherStatusesWithoutChanges(WorkItemStatus status)
    {
        var item = Item(status: status);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, Context), item);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Succeeded)]
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    public void CompleteExecution_AllOutcomesRequireReviewAndRejectFurtherChanges(WorkExecutionOutcome outcome)
    {
        var actor = Actor();
        var (item, execution, _) = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow();
        var completionContext = Context with { Now = Context.Now.AddMinutes(1) };

        var (returnedItem, returnedExecution, events) = item.CompleteExecution(
            execution, actor, outcome, "Attempt summary", completionContext).ToValueOrThrow();

        Assert.Same(item, returnedItem);
        Assert.Same(execution, returnedExecution);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
        Assert.Equal(1, item.AttemptCount);
        Assert.Equal(2, item.Version);
        Assert.Equal(2, execution.Version);
        Assert.Equal(completionContext.Now, execution.CompletedAt);
        Assert.Equal(outcome, execution.Outcome);
        Assert.Equal("Attempt summary", execution.Summary);
        var completed = Assert.IsType<WorkExecutionCompleted>(events[0]);
        AssertAudit(completed, execution.Id.Value, nameof(WorkExecution), 2, completionContext);
        Assert.Equal(outcome, completed.Outcome);
        Assert.Equal("Attempt summary", completed.Summary);
        Assert.Equal(execution.CompletedAt, completed.CompletedAt);
        var itemCompleted = Assert.IsType<WorkItemExecutionCompleted>(events[1]);
        AssertAudit(itemCompleted, item.Id.Value, nameof(WorkItem), 2, completionContext);
        Assert.Equal(WorkItemStatus.InProgress, itemCompleted.OldStatus);
        Assert.Equal(WorkItemStatus.AwaitingReview, itemCompleted.NewStatus);
        Assert.Equal(execution.Id, itemCompleted.ExecutionId);
        Assert.Equal(outcome, itemCompleted.Outcome);
        Assert.Equal(2, events.Length);
        Assert.True(item.StartExecution(actor, [], null, null, completionContext).IsFailure);
        Assert.True(item.CompleteExecution(execution, actor, outcome, "Changed", completionContext).IsFailure);
        Assert.Equal(outcome, execution.Outcome);
        Assert.Equal("Attempt summary", execution.Summary);
        Assert.True(execution.PrepareCompletion(outcome, "Changed", completionContext.Now,
            CallerAttribution.UnknownLegacy()).IsFailure);
        Assert.Equal("Attempt summary", completed.Summary);
    }

    [Fact]
    public void CompleteExecution_RejectsWrongExecutorContextItemAndCurrentExecution()
    {
        var actor = Actor();
        var (item, execution, _) = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow();
        var otherActor = WorkActor.New(new WorkActorId(Guid.NewGuid()), WorkActorKind.Human,
            "Other", null, 1, true).ToValueOrThrow();
        AssertCompleteFailed(item.CompleteExecution(execution, otherActor, WorkExecutionOutcome.Succeeded,
            "Summary", Context with { ActorId = otherActor.Id }), item, execution);
        AssertCompleteFailed(item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded,
            "Summary", Context with { ActorId = otherActor.Id }), item, execution);
        var wrongItem = Item(status: WorkItemStatus.InProgress, id: 2);
        AssertCompleteFailed(wrongItem.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded,
            "Summary", Context), wrongItem, execution);
        var wrongExecution = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow().Item2;
        AssertCompleteFailed(item.CompleteExecution(wrongExecution, actor, WorkExecutionOutcome.Succeeded,
            "Summary", Context), item, wrongExecution);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void CompleteExecution_InvalidSummaryPreservesBothAggregates(string? summary)
    {
        var actor = Actor();
        var (item, execution, _) = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow();
        AssertCompleteFailed(item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded,
            summary!, Context), item, execution);
    }

    [Fact]
    public void ExecutionOperations_InvalidContextAndTimesPreserveBothAggregates()
    {
        var item = Item();
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, null!), item);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, Context with { Now = default }), item);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null,
            Context with { Now = item.CreatedAt.AddTicks(-1) }), item);
        var (startedItem, execution, _) = item.StartExecution(Actor(), [], null, null, Context).ToValueOrThrow();
        AssertCompleteFailed(item.CompleteExecution(execution, Actor(), (WorkExecutionOutcome)0,
            "Summary", Context), startedItem, execution);
        AssertCompleteFailed(item.CompleteExecution(execution, Actor(), WorkExecutionOutcome.Succeeded,
            "Summary", Context with { Now = Context.Now.AddTicks(-1) }), startedItem, execution);
        item = WorkItem.New(item.Id, item.ParentId, item.Title, item.Description, item.Version, item.Status,
            item.Kind, item.Dependencies, item.VerificationCriteria, item.CreatedAt,
            Context.Now.AddMinutes(2), item.CurrentExecutionId, item.AttemptCount).ToValueOrThrow();
        AssertCompleteFailed(item.CompleteExecution(execution, Actor(), WorkExecutionOutcome.Succeeded,
            "Summary", Context with { Now = Context.Now.AddMinutes(1) }), item, execution);
    }

    [Fact]
    public void ExecutionOperations_VersionAndAttemptOverflowPreserveBothAggregates()
    {
        var item = Item(version: int.MaxValue);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, Context), item);
        item = Item(attempts: int.MaxValue);
        AssertStartFailed(item.StartExecution(Actor(), [], null, null, Context), item);
        var (_, execution, _) = Item().StartExecution(Actor(), [], null, null, Context).ToValueOrThrow();
        var fullVersionItem = WorkItem.New(execution.WorkItemId, null, "Title", "Description", int.MaxValue,
            WorkItemStatus.InProgress, WorkItemKind.General, [], [], Context.Now.AddDays(-1),
            Context.Now, execution.Id, 1).ToValueOrThrow();
        AssertCompleteFailed(fullVersionItem.CompleteExecution(execution, Actor(), WorkExecutionOutcome.Succeeded,
            "Summary", Context), fullVersionItem, execution);
        var fullVersionExecution = WorkExecution.New(execution.Id, execution.WorkItemId, execution.ExecutorId,
            execution.ExecutorKind, 1, null, null, int.MaxValue, Context.Now, null, null, null).ToValueOrThrow();
        var validItem = WorkItem.New(execution.WorkItemId, null, "Title", "Description", 1,
            WorkItemStatus.InProgress, WorkItemKind.General, [], [], Context.Now.AddDays(-1),
            Context.Now, execution.Id, 1).ToValueOrThrow();
        AssertCompleteFailed(validItem.CompleteExecution(fullVersionExecution, Actor(), WorkExecutionOutcome.Succeeded,
            "Summary", Context), validItem, fullVersionExecution);
    }

    [Fact]
    public void CompleteExecution_SecondAggregateFailureLeavesBothSnapshotsUnchanged()
    {
        var actor = Actor();
        var (_, execution, events) = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow();
        var item = WorkItem.New(execution.WorkItemId, null, "Title", "Description", int.MaxValue,
            WorkItemStatus.InProgress, WorkItemKind.General, [], [], Context.Now.AddDays(-1),
            Context.Now, execution.Id, execution.AttemptNumber).ToValueOrThrow();
        var itemBefore = JsonSerializer.Serialize(item);
        var executionBefore = JsonSerializer.Serialize(execution);
        var eventsBefore = JsonSerializer.Serialize(events);

        Assert.True(item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded,
            "Summary", Context with { Now = Context.Now.AddMinutes(1) }).IsFailure);

        Assert.Equal(itemBefore, JsonSerializer.Serialize(item));
        Assert.Equal(executionBefore, JsonSerializer.Serialize(execution));
        Assert.Equal(eventsBefore, JsonSerializer.Serialize(events));
    }

    [Fact]
    public void CompleteExecution_DeactivatedOwningActorCanSettleExistingAttempt()
    {
        var actor = Actor();
        var (item, execution, _) = Item().StartExecution(actor, [], null, null, Context).ToValueOrThrow();
        actor.Deactivate(Context).ToValueOrThrow();

        Assert.True(item.CompleteExecution(execution, actor, WorkExecutionOutcome.Abandoned,
            "Actor stopped", Context).IsSuccess);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
    }

    [Fact]
    public void StartExecution_RejectsNullArgumentsWithoutItemChanges()
    {
        var item = Item();
        var before = JsonSerializer.Serialize(item);
        Assert.True(item.StartExecution(null!, [], null, null, Context).IsFailure);
        Assert.True(item.StartExecution(Actor(), null!, null, null, Context).IsFailure);
        Assert.True(item.StartExecution(Actor(), [null!], null, null, Context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(item));
    }

    internal static WorkItem Item(WorkItemStatus status = WorkItemStatus.Ready, int attempts = 0,
        int version = 1, WorkItemId[]? dependencies = null, int id = 1) =>
        WorkItem.New(new WorkItemId(new Guid(id, 0, 0, new byte[8])), null, "Title", "Description", version,
            status, WorkItemKind.General, dependencies ?? [], [], Context.Now.AddDays(-1), null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                ? new WorkExecutionId(Guid.NewGuid()) : null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? Math.Max(1, attempts) : attempts)
            .ToValueOrThrow();

    private static WorkActor Actor(WorkActorKind kind = WorkActorKind.Human) =>
        WorkActor.New(Context.ActorId, kind, "Executor",
            kind == WorkActorKind.Agent ? new AgentProfileId(Guid.NewGuid()) : null, 1, true).ToValueOrThrow();

    private static void AssertAudit(WorkDomainEvent audit, Guid id, string type, int version, MutationContext context)
    {
        Assert.Equal(id, audit.AggregateId);
        Assert.Equal(type, audit.AggregateType);
        Assert.Equal(context.ActorId, audit.ActorId);
        Assert.Equal(version, audit.Version);
        Assert.Equal(context.Now, audit.OccurredAtUtc);
    }

    private static void AssertStartFailed(Result<(WorkItem, WorkExecution, Event[])> result, WorkItem item)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.True(item.Version is 1 or int.MaxValue);
        Assert.Null(item.UpdatedAt);
    }

    private static void AssertCompleteFailed(Result<(WorkItem, WorkExecution, Event[])> result,
        WorkItem item, WorkExecution execution)
    {
        Assert.True(result.IsFailure, result.Error?.Message);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Null(execution.CompletedAt);
        Assert.Null(execution.Outcome);
        Assert.Null(execution.Summary);
        Assert.Equal(WorkItemStatus.InProgress, item.Status);
    }
}
