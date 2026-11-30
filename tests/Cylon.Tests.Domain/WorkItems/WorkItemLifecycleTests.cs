using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkItems;

public class WorkItemLifecycleTests
{
    private static readonly MutationContext Context = new(
        new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000010")),
        new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void IntentOperations_EmitSpecificEventsAndUpdateState()
    {
        var readyItem = NewItem();
        var readyEvent = Assert.IsType<WorkItemMarkedReady>(
            Assert.Single(readyItem.MarkReady(Context).ToValueOrThrow().Item2));
        AssertLifecycleEvent(readyEvent, readyItem, WorkItemStatus.Backlog, WorkItemStatus.Ready);

        var blockedItem = NewItem(status: WorkItemStatus.Blocked);
        var unblockedEvent = Assert.IsType<WorkItemUnblocked>(
            Assert.Single(blockedItem.Unblock(Context).ToValueOrThrow().Item2));
        AssertLifecycleEvent(unblockedEvent, blockedItem, WorkItemStatus.Blocked, WorkItemStatus.Ready);

        var cancellableItem = NewItem(status: WorkItemStatus.Ready);
        var cancelledEvent = Assert.IsType<WorkItemCancelled>(
            Assert.Single(cancellableItem.Cancel("No longer needed", Context).ToValueOrThrow().Item2));
        AssertLifecycleEvent(cancelledEvent, cancellableItem, WorkItemStatus.Ready, WorkItemStatus.Cancelled);
        Assert.Equal("No longer needed", cancelledEvent.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Block_WithMissingReason_PreservesStateAndReturnsNoEvents(string? reason)
    {
        var item = NewItem(status: WorkItemStatus.InProgress);

        AssertFailed(item.Block(reason!, Context), item, WorkItemStatus.InProgress);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Cancel_WithMissingReason_PreservesStateAndReturnsNoEvents(string? reason)
    {
        var item = NewItem();

        AssertFailed(item.Cancel(reason!, Context), item, WorkItemStatus.Backlog);
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public void MarkReady_OnlyChangesBacklogItems(WorkItemStatus status)
    {
        var item = NewItem(status: status);

        if (status == WorkItemStatus.Backlog)
            AssertChanged(item.MarkReady(Context), item, WorkItemStatus.Ready);
        else if (status == WorkItemStatus.Ready)
            AssertNoOp(item.MarkReady(Context), item, status, 1, null);
        else
            AssertFailed(item.MarkReady(Context), item, status);
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Block_RejectsUnsafeItemOnlyChanges(WorkItemStatus status)
    {
        var item = NewItem(status: status);

        if (status == WorkItemStatus.Blocked)
            AssertNoOp(item.Block("Still blocked", Context), item, status, 1, null);
        else
            AssertFailed(item.Block("Needs input", Context), item, status);
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Unblock_OnlyChangesBlockedItems(WorkItemStatus status)
    {
        var item = NewItem(status: status);

        if (status == WorkItemStatus.Blocked)
            AssertChanged(item.Unblock(Context), item, WorkItemStatus.Ready);
        else if (status == WorkItemStatus.Ready)
            AssertNoOp(item.Unblock(Context), item, status, 1, null);
        else
            AssertFailed(item.Unblock(Context), item, status);
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Cancel_RequiresNonTerminalItemWithoutExecutionOrPendingReview(WorkItemStatus status)
    {
        var item = NewItem(status: status);

        if (status is WorkItemStatus.Done or WorkItemStatus.Cancelled
            or WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview)
            AssertFailed(item.Cancel("No longer needed", Context), item, status);
        else
        {
            var change = item.Cancel("No longer needed", Context).ToValueOrThrow();
            var cancelled = Assert.IsType<WorkItemCancelled>(Assert.Single(change.Item2));
            AssertLifecycleEvent(cancelled, item, status, WorkItemStatus.Cancelled);
            Assert.Equal("No longer needed", cancelled.Reason);
        }
    }

    [Fact]
    public void IntentOperations_WithInvalidContextPreserveState()
    {
        var invalidContext = Context with { Now = default };
        var readyItem = NewItem();
        AssertFailed(readyItem.MarkReady(invalidContext), readyItem, WorkItemStatus.Backlog);
        AssertFailed(readyItem.MarkReady(Context with { ActorId = default }), readyItem, WorkItemStatus.Backlog);

        var inProgressItem = NewItem(status: WorkItemStatus.InProgress);
        AssertFailed(inProgressItem.Block("Needs input", invalidContext), inProgressItem, WorkItemStatus.InProgress);

        var blockedItem = NewItem(status: WorkItemStatus.Blocked);
        AssertFailed(blockedItem.Unblock(invalidContext), blockedItem, WorkItemStatus.Blocked);

        var cancellableItem = NewItem();
        AssertFailed(cancellableItem.Cancel("No longer needed", invalidContext), cancellableItem,
            WorkItemStatus.Backlog);
    }

    [Fact]
    public void IntentOperations_WithTimeBeforeCreationPreserveState()
    {
        var item = NewItem();
        var earlyContext = Context with { Now = item.CreatedAt.AddTicks(-1) };

        AssertFailed(item.MarkReady(earlyContext), item, WorkItemStatus.Backlog);
    }

    [Fact]
    public void IntentNoOps_DoNotChangeVersionOrTimestamp()
    {
        var readyItem = NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now);
        AssertNoOp(readyItem.MarkReady(Context), readyItem, WorkItemStatus.Ready, 2, Context.Now);

        var blockedItem = NewItem(status: WorkItemStatus.Blocked, version: 2, updatedAt: Context.Now);
        AssertNoOp(blockedItem.Block("Still blocked", Context), blockedItem, WorkItemStatus.Blocked, 2, Context.Now);

        var readyItemToUnblock = NewItem(status: WorkItemStatus.Ready, version: 2, updatedAt: Context.Now);
        AssertNoOp(readyItemToUnblock.Unblock(Context), readyItemToUnblock,
            WorkItemStatus.Ready, 2, Context.Now);
    }

    public static TheoryData<WorkItemStatus> Statuses()
    {
        var data = new TheoryData<WorkItemStatus>();
        foreach (var status in Enum.GetValues<WorkItemStatus>())
            data.Add(status);
        return data;
    }

    private static WorkItem NewItem(
        WorkItemStatus status = WorkItemStatus.Backlog,
        int version = 1,
        DateTimeOffset? updatedAt = null) =>
        WorkItem.New(
            new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000001")),
            null,
            "Title",
            "Description",
            version,
            status,
            WorkItemKind.General,
            [],
            [],
            new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero),
            updatedAt,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview
                ? new WorkExecutionId(Guid.Parse("00000000-0000-0000-0000-000000000030")) : null,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? 1 : 0).ToValueOrThrow();

    private static void AssertChanged(
        Result<(WorkItem, Event[])> result,
        WorkItem item,
        WorkItemStatus expectedStatus)
    {
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Same(item, result.ToValueOrThrow().Item1);
        Assert.Equal(expectedStatus, item.Status);
        Assert.Equal(2, item.Version);
        Assert.Equal(Context.Now, item.UpdatedAt);
        Assert.Single(result.ToValueOrThrow().Item2);
    }

    private static void AssertNoOp(
        Result<(WorkItem, Event[])> result,
        WorkItem item,
        WorkItemStatus expectedStatus,
        int expectedVersion,
        DateTimeOffset? expectedUpdatedAt)
    {
        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Same(item, result.ToValueOrThrow().Item1);
        Assert.Empty(result.ToValueOrThrow().Item2);
        Assert.Equal(expectedStatus, item.Status);
        Assert.Equal(expectedVersion, item.Version);
        Assert.Equal(expectedUpdatedAt, item.UpdatedAt);
    }

    private static void AssertFailed(
        Result<(WorkItem, Event[])> result,
        WorkItem item,
        WorkItemStatus expectedStatus)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Equal(expectedStatus, item.Status);
        Assert.Equal(1, item.Version);
        Assert.Null(item.UpdatedAt);
    }

    private static void AssertLifecycleEvent(
        WorkDomainEvent workEvent,
        WorkItem item,
        WorkItemStatus oldStatus,
        WorkItemStatus newStatus)
    {
        Assert.Equal(item.Id.Value, workEvent.AggregateId);
        Assert.Equal(nameof(WorkItem), workEvent.AggregateType);
        Assert.Equal(Context.ActorId, workEvent.ActorId);
        Assert.Equal(item.Version, workEvent.Version);
        Assert.Equal(Context.Now, workEvent.OccurredAtUtc);
        Assert.Equal(2, item.Version);
        Assert.Equal(Context.Now, item.UpdatedAt);
        Assert.Equal(newStatus, item.Status);
        switch (workEvent)
        {
            case WorkItemMarkedReady markedReady:
                Assert.Equal(oldStatus, markedReady.OldStatus);
                Assert.Equal(newStatus, markedReady.NewStatus);
                break;
            case WorkItemBlocked blocked:
                Assert.Equal(oldStatus, blocked.OldStatus);
                Assert.Equal(newStatus, blocked.NewStatus);
                break;
            case WorkItemUnblocked unblocked:
                Assert.Equal(oldStatus, unblocked.OldStatus);
                Assert.Equal(newStatus, unblocked.NewStatus);
                break;
            case WorkItemCancelled cancelled:
                Assert.Equal(oldStatus, cancelled.OldStatus);
                Assert.Equal(newStatus, cancelled.NewStatus);
                break;
        }
    }
}
