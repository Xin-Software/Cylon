using System.Text.Json;
using Cylon.Application;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkExecutions;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;
using DomainExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkExecutionReader(SqlitePersistenceContext context) : IWorkExecutionReadStore
{
    public async Task<Result<WorkExecutionReadModel[]>> ReadForWorkItemAsync(
        Guid workItemId,
        CancellationToken cancellationToken = default)
    {
        var payloads = await context.WorkExecutions.AsNoTracking()
            .Where(execution => execution.WorkItemId == workItemId.ToString())
            .OrderBy(execution => execution.AttemptNumber)
            .Select(execution => execution.Payload)
            .ToArrayAsync(cancellationToken);
        var executions = payloads.Select(Deserialize).Select(ToContract).ToArray();
        return executions.ToResult();
    }

    private static WorkExecution Deserialize(string payload)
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

    private static WorkExecutionReadModel ToContract(WorkExecution execution) =>
        new(execution.Id.Value, execution.WorkItemId.Value,
            execution.LegacyExecutorId is { } executorId ? executorId.Value : null,
            execution.LegacyExecutorKind is { } kind ? kind.ToContract() : null,
            execution.AttemptNumber, execution.Provider,
            execution.Model, execution.Version, execution.StartedAt, execution.CompletedAt,
            execution.Outcome?.ToContract(), execution.Summary,
            execution.StartAttribution.ToContract(), execution.CompletionAttribution?.ToContract(), execution.RequestedModel);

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
        DomainExecutionOutcome? Outcome,
        string? Summary,
        AttributionSnapshot? CompletionAttribution,
        string? RequestedModel);

    private sealed record AttributionSnapshot(
        AttributionKind Kind,
        string? Label,
        AttributionSource Source);
}
