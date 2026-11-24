using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using System.Text.Json;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemExecutionStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly WorkExecutionId ExecutionId = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    private static readonly WorkActorId ActorId = new(Guid.Parse("00000000-0000-0000-0000-000000000002"));

    [Theory]
    [InlineData(WorkItemStatus.InProgress)]
    [InlineData(WorkItemStatus.AwaitingReview)]
    public void New_ActiveOrPendingStateRequiresCurrentExecutionAndPositiveAttemptCount(WorkItemStatus status)
    {
        Assert.True(NewItem(status, null, 1).IsFailure);
        Assert.True(NewItem(status, ExecutionId, 0).IsFailure);
        Assert.True(NewItem(status, default(WorkExecutionId), 1).IsFailure);
        var item = NewItem(status, ExecutionId, 2).ToValueOrThrow();
        Assert.Equal(ExecutionId, item.CurrentExecutionId);
        Assert.Equal(2, item.AttemptCount);
        Assert.Equal(status, item.Status);
    }

    [Theory]
    [InlineData(WorkItemStatus.Backlog)]
    [InlineData(WorkItemStatus.Ready)]
    [InlineData(WorkItemStatus.Rejected)]
    [InlineData(WorkItemStatus.Done)]
    [InlineData(WorkItemStatus.Cancelled)]
    public void New_OtherStatusesDisallowCurrentExecutionButRetainAttemptHistory(WorkItemStatus status)
    {
        Assert.True(NewItem(status, ExecutionId, 1).IsFailure);
        Assert.True(NewItem(status, null, -1).IsFailure);
        Assert.Equal(0, NewItem(status, null, 0).ToValueOrThrow().AttemptCount);
        Assert.Equal(2, NewItem(status, null, 2).ToValueOrThrow().AttemptCount);
    }

    [Fact]
    public void TransitionStatus_CannotBypassRecoveryForBlockedAttempt()
    {
        var item = NewItem(WorkItemStatus.Blocked, ExecutionId, 1).ToValueOrThrow();
        var context = new MutationContext(ActorId, Now);

        Assert.True(item.TransitionStatus(WorkItemStatus.AwaitingReview, context).IsFailure);
        Assert.Equal(WorkItemStatus.Blocked, item.Status);
        Assert.Equal(ExecutionId, item.CurrentExecutionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ItemOnlyIntents_PreserveExecutionAndAuditStateDuringExecutionOrPendingReview(bool complete)
    {
        var context = new MutationContext(ActorId, Now);
        var actor = WorkActor.New(ActorId, WorkActorKind.Human, "Executor", null, 1, true).ToValueOrThrow();
        var (item, execution, startedEvents) = NewItem(WorkItemStatus.Ready, null, 0).ToValueOrThrow()
            .StartExecution(actor, [], null, null, context).ToValueOrThrow();
        if (complete)
            item.CompleteExecution(execution, actor, WorkExecutionOutcome.Abandoned, "Stopped", context)
                .ToValueOrThrow();
        var itemSnapshot = JsonSerializer.Serialize(item);
        var executionSnapshot = JsonSerializer.Serialize(execution);

        Assert.True(item.Block("Needs input", context).IsFailure);
        Assert.True(item.Cancel("Stop", context).IsFailure);
        Assert.True(item.Unblock(context).IsFailure);
        Assert.Equal(itemSnapshot, JsonSerializer.Serialize(item));
        Assert.Equal(executionSnapshot, JsonSerializer.Serialize(execution));
        Assert.Equal(WorkItemStatus.Ready, Assert.IsType<WorkItemExecutionStarted>(startedEvents[1]).OldStatus);
        Assert.Equal(1, Assert.IsType<WorkExecutionStarted>(startedEvents[0]).Version);
        Assert.Equal(1, Assert.IsType<WorkItemExecutionStarted>(startedEvents[1]).AttemptNumber);
    }

    [Fact]
    public void CommitState_RejectsDecreasingAttemptHistoryAndTimestampWithoutChanges()
    {
        var item = NewItem(WorkItemStatus.Ready, null, 3).ToValueOrThrow();
        item.SetTitle("Changed", new MutationContext(ActorId, Now)).ToValueOrThrow();
        var before = JsonSerializer.Serialize(item);

        Assert.True(item.CommitState(item.CurrentState with { AttemptCount = 2 }).IsFailure);
        Assert.True(item.CommitState(item.CurrentState with { UpdatedAt = Now.AddTicks(-1) }).IsFailure);
        Assert.True(item.CommitState(item.CurrentState with { UpdatedAt = null }).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(item));
        Assert.True(item.MarkReady(new MutationContext(ActorId, Now.AddTicks(-1))).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(item));
    }

    private static Result<WorkItem> NewItem(WorkItemStatus status, WorkExecutionId? executionId, int attempts) =>
        WorkItem.New(new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000003")),
            null, "Title", "Description", 1, status, WorkItemKind.General, [], [],
            Now.AddDays(-1), null, executionId, attempts);
}
