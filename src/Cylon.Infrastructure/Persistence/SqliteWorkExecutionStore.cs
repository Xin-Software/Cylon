using System.Text.Json;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Microsoft.Data.Sqlite;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkExecutionStore(SqliteTransaction transaction)
    : SqliteSnapshotStore<WorkExecution, WorkExecutionId>(transaction, "work_executions")
{
    protected override Guid Id(WorkExecution item) => item.Id.Value;
    protected override Guid Id(WorkExecutionId id) => id.Value;
    protected override int Version(WorkExecution item) => item.Version;
    protected override string ExtraColumns => ", work_item_id, executor_id, attempt_number, completed";
    protected override string ExtraValues => ", $item, $executor, $attempt, $completed";
    protected override string ExtraUpdates => ", completed = $completed";

    protected override void AddParameters(SqliteCommand command, WorkExecution item)
    {
        command.Parameters.AddWithValue("$item", item.WorkItemId.Value.ToString());
        command.Parameters.AddWithValue("$executor", item.ExecutorId.Value.ToString());
        command.Parameters.AddWithValue("$attempt", item.AttemptNumber);
        command.Parameters.AddWithValue("$completed", item.IsCompleted ? 1 : 0);
    }

    protected override Result<Unit> ValidateAdd(WorkExecution item)
    {
        if (item.IsCompleted)
            return Error.Validation("A new execution cannot be completed.").ToFailureResult<Unit>();
        using var command = Transaction.Command(
            "SELECT COUNT(*) FROM work_executions WHERE work_item_id = $item AND attempt_number = $attempt");
        command.Parameters.AddWithValue("$item", item.WorkItemId.Value.ToString());
        command.Parameters.AddWithValue("$attempt", item.AttemptNumber);
        return Convert.ToInt32(command.ExecuteScalar()) == 0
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
