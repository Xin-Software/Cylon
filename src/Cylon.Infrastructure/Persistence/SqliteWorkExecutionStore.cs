using System.Text.Json;
using Cylon.Domain;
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
        !original.IsCompleted && (item.IsCompleted || item.Model != original.Model)
        && item.WorkItemId == original.WorkItemId
        && item.LegacyExecutorId == original.LegacyExecutorId
        && item.LegacyExecutorKind == original.LegacyExecutorKind
        && item.StartAttribution == original.StartAttribution
        && item.AttemptNumber == original.AttemptNumber
        && item.RequestedModel == original.RequestedModel
        && item.Provider == original.Provider && item.StartedAt == original.StartedAt
        && (item.Model == original.Model || original.RequestedModel is not null && original.Model == "unknown"
            && !string.IsNullOrWhiteSpace(item.Model) && item.Model != "unknown")
            ? Result<Unit>.Success()
            : Error.Validation("Only completion or actual model evidence can change an open execution.").ToFailureResult<Unit>();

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
            ExecutorId = item.LegacyExecutorId is { } executorId ? executorId.Value.ToString() : null,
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
        var startAttribution = ToAttribution(data.StartAttribution);
        var completionAttribution = ToAttribution(data.CompletionAttribution);
        if (startAttribution is null)
        {
            if (!data.ExecutorId.HasValue || !data.ExecutorKind.HasValue)
                throw new InvalidOperationException("The stored legacy execution has no executor snapshot.");
            return WorkExecution.New(data.Id, data.WorkItemId, data.ExecutorId.Value, data.ExecutorKind.Value,
                data.AttemptNumber, data.Provider, data.Model, data.Version, data.StartedAt,
                data.CompletedAt, data.Outcome, data.Summary).Value
                ?? throw new InvalidOperationException("The stored execution is invalid.");
        }

        return WorkExecution.New(data.Id, data.WorkItemId, startAttribution,
            data.AttemptNumber, data.Provider, data.Model, data.Version, data.StartedAt,
            data.CompletedAt, data.Outcome, data.Summary, completionAttribution,
            data.ExecutorId, data.ExecutorKind, data.RequestedModel).Value
            ?? throw new InvalidOperationException("The stored execution is invalid.");
    }

    private static CallerAttribution? ToAttribution(AttributionSnapshot? value) =>
        value is null ? null : value.Source switch
        {
            AttributionSource.Caller => CallerAttribution.CreateCaller(value.Kind, value.Label).ToValueOrThrow(),
            AttributionSource.Legacy => CallerAttribution.CreateLegacy(value.Kind, value.Label).ToValueOrThrow(),
            _ => throw new InvalidOperationException("The stored execution attribution is invalid.")
        };

    private sealed record Snapshot(
        WorkExecutionId Id,
        WorkItemId WorkItemId,
        WorkActorId? ExecutorId,
        WorkActorKind? ExecutorKind,
        AttributionSnapshot? StartAttribution,
        int AttemptNumber,
        string? Provider,
        string? Model,
        int Version,
        DateTimeOffset StartedAt,
        DateTimeOffset? CompletedAt,
        WorkExecutionOutcome? Outcome,
        string? Summary,
        AttributionSnapshot? CompletionAttribution,
        string? RequestedModel);

    private sealed record AttributionSnapshot(
        AttributionKind Kind,
        string? Label,
        AttributionSource Source);
}
