using System.Text.Json;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkExecutionStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkExecution, WorkExecutionId>(transaction)
{
    protected override Guid Id(WorkExecution item) => item.Id.Value;
    protected override Guid Id(WorkExecutionId id) => id.Value;
    protected override int Version(WorkExecution item) => item.Version;
    protected override Result<Unit> ValidateAdd(WorkExecution item)
    {
        if (item.IsCompleted)
            return Error.Validation("A new execution cannot be completed.").ToFailureResult<Unit>();
        return !Context.WorkExecutions.AsNoTracking().Any(execution =>
            execution.WorkItemId == item.WorkItemId.Value.ToString()
            && execution.AttemptNumber == item.AttemptNumber)
            ? Result<Unit>.Success()
            : Error.Validation("An execution already exists for this attempt.").ToFailureResult<Unit>();
    }

    protected override Result<Unit> ValidateChange(WorkExecution item, WorkExecution original) =>
        !original.IsCompleted && item.IsCompleted
        && item.WorkItemId == original.WorkItemId && item.ExecutorId == original.ExecutorId
        && item.ExecutorKind == original.ExecutorKind && item.AttemptNumber == original.AttemptNumber
        && item.Provider == original.Provider && item.Model == original.Model && item.StartedAt == original.StartedAt
            ? Result<Unit>.Success()
            : Error.Validation("Only completion can change an execution; its identity and snapshots are immutable.").ToFailureResult<Unit>();

    protected override StoredSnapshot? Current(Guid id) =>
        Context.WorkExecutions.AsNoTracking().Where(execution => execution.Id == id.ToString())
            .Select(execution => (StoredSnapshot?)new StoredSnapshot(execution.Version, execution.Payload)).SingleOrDefault();
    protected override void Insert(WorkExecution item, string payload)
    {
        Context.WorkExecutions.Add(new()
        {
            Id = Id(item).ToString(),
            Version = Version(item),
            WorkItemId = item.WorkItemId.Value.ToString(),
            ExecutorId = item.ExecutorId.Value.ToString(),
            AttemptNumber = item.AttemptNumber,
            Completed = item.IsCompleted ? 1 : 0,
            Payload = payload
        });
        Context.SaveChanges();
    }
    protected override bool Update(WorkExecution item, string payload, int expectedVersion, string expectedPayload) =>
        Context.WorkExecutions.Where(execution => execution.Id == Id(item).ToString()
                && execution.Version == expectedVersion && execution.Payload == expectedPayload)
            .ExecuteUpdate(setters => setters
                .SetProperty(execution => execution.Version, Version(item))
                .SetProperty(execution => execution.Completed, item.IsCompleted ? 1 : 0)
                .SetProperty(execution => execution.Payload, payload)) == 1;

    protected override WorkExecution Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<Snapshot>(payload)
            ?? throw new InvalidOperationException("The stored execution is invalid.");
        return WorkExecution.New(data.Id, data.WorkItemId, data.ExecutorId, data.ExecutorKind,
            data.AttemptNumber, data.Provider, data.Model, data.Version, data.StartedAt,
            data.CompletedAt, data.Outcome, data.Summary).Value
            ?? throw new InvalidOperationException("The stored execution is invalid.");
    }

    private sealed record Snapshot(WorkExecutionId Id, WorkItemId WorkItemId, WorkActorId ExecutorId,
        WorkActorKind ExecutorKind, int AttemptNumber, string? Provider, string? Model, int Version,
        DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, WorkExecutionOutcome? Outcome, string? Summary);
}
