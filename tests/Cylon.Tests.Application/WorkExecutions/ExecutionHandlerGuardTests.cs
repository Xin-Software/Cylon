using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkExecutions;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using WorkExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;

namespace Cylon.Tests.Application.WorkExecutions;

public sealed class ExecutionHandlerGuardTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly MutationContext Context = MutationContext.ForCaller(
        new(AttributionKind.Human, null, AttributionSource.Caller), Now);

    [Theory]
    [InlineData("current-execution")]
    [InlineData("work-item")]
    [InlineData("attempt")]
    public async Task Completion_MismatchedCurrentAttempt_PreservesBothAggregates(string mismatch)
    {
        var itemId = new WorkItemId(Guid.NewGuid());
        var executionId = new WorkExecutionId(Guid.NewGuid());
        var item = Item(itemId, WorkItemStatus.InProgress,
            mismatch == "current-execution" ? new(Guid.NewGuid()) : executionId, 1);
        var execution = WorkExecution.New(executionId,
            mismatch == "work-item" ? new(Guid.NewGuid()) : itemId,
            Cylon.Domain.CallerAttribution.CreateCaller(Cylon.Domain.AttributionKind.Human, "starter").Value!,
            mismatch == "attempt" ? 2 : 1, null, null, 1, Now, null, null, null, null).Value!;
        var items = new SnapshotStore<WorkItem, WorkItemId>(new() { [itemId] = item });
        var executions = new SnapshotStore<WorkExecution, WorkExecutionId>(new() { [executionId] = execution });
        var events = new EventSink();
        var handler = new CompleteWorkExecutionHandler(items, executions, events);

        var result = await handler.HandleAsync(new(itemId.Value, executionId.Value,
            WorkExecutionOutcome.Succeeded, "Summary", Context, item.Version));

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(WorkItemStatus.InProgress, item.Status);
        Assert.Equal(2, item.Version);
        Assert.False(execution.IsCompleted);
        Assert.Null(execution.CompletionAttribution);
        Assert.Equal(0, items.Saves);
        Assert.Equal(0, executions.Saves);
        Assert.Empty(events.Drain());
    }

    [Theory]
    [InlineData(WorkItemStatus.Done, true)]
    [InlineData(WorkItemStatus.Ready, false)]
    [InlineData(null, false)]
    public async Task Start_LoadsDeclaredDependency_AndUsesItsStoredState(WorkItemStatus? dependencyStatus, bool succeeds)
    {
        var dependencyId = new WorkItemId(Guid.NewGuid());
        var item = Item(new(Guid.NewGuid()), WorkItemStatus.Ready, null, 0, [dependencyId]);
        var snapshots = new Dictionary<WorkItemId, WorkItem> { [item.Id] = item };
        if (dependencyStatus.HasValue)
            snapshots.Add(dependencyId, Item(dependencyId, dependencyStatus.Value, null, 0));
        var items = new SnapshotStore<WorkItem, WorkItemId>(snapshots);
        var executions = new SnapshotStore<WorkExecution, WorkExecutionId>([]);
        var events = new EventSink();
        var handler = new StartWorkExecutionHandler(items, executions, events);

        var result = await handler.HandleAsync(new(item.Id.Value, null, null, Context, item.Version));

        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal([item.Id, dependencyId], items.LoadedIds);
        Assert.Equal(succeeds ? WorkItemStatus.InProgress : WorkItemStatus.Ready, item.Status);
        Assert.Equal(succeeds ? 1 : 0, item.AttemptCount);
        Assert.Equal(succeeds ? 1 : 0, items.Saves);
        Assert.Equal(succeeds ? 1 : 0, executions.Adds);
        Assert.Equal(succeeds ? 2 : 0, events.Drain().Length);
    }

    private static WorkItem Item(WorkItemId id, WorkItemStatus status, WorkExecutionId? executionId,
        int attempt, WorkItemId[]? dependencies = null) =>
        WorkItem.New(id, null, "Item", "Description", 2, status, WorkItemKind.General,
            dependencies ?? [], [], Now, Now, executionId, attempt).Value!;

    private sealed class SnapshotStore<T, TId>(Dictionary<TId, T> snapshots) : IStore<T, TId>
        where T : IAggregateRoot
        where TId : notnull
    {
        public List<TId> LoadedIds { get; } = [];
        public int Saves { get; private set; }
        public int Adds { get; private set; }

        public Task<Result<T>> LoadAsync(TId id, CancellationToken cancellationToken = default)
        {
            LoadedIds.Add(id);
            return Task.FromResult(snapshots.TryGetValue(id, out var item)
                ? item.ToResult()
                : Error.NotFound("Snapshot is missing.").ToFailureResult<T>());
        }

        public Result<Unit> Add(T item)
        {
            Adds++;
            return Result<Unit>.Success();
        }

        public Task<Result<Unit>> SaveAsync(T item, CancellationToken cancellationToken = default)
        {
            Saves++;
            return Task.FromResult(Result<Unit>.Success());
        }
    }
}
