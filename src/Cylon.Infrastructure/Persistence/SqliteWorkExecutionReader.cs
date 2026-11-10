using System.Text.Json;
using Cylon.Application;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkExecutions;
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
        return WorkExecution.New(data.Id, data.WorkItemId, data.ExecutorId, data.ExecutorKind,
            data.AttemptNumber, data.Provider, data.Model, data.Version, data.StartedAt,
            data.CompletedAt, data.Outcome, data.Summary).Value
            ?? throw new InvalidOperationException("The stored execution is invalid.");
    }

    private static WorkExecutionReadModel ToContract(WorkExecution execution) =>
        new(execution.Id.Value, execution.WorkItemId.Value, execution.ExecutorId.Value,
            execution.ExecutorKind.ToContract(), execution.AttemptNumber, execution.Provider,
            execution.Model, execution.Version, execution.StartedAt, execution.CompletedAt,
            execution.Outcome?.ToContract(), execution.Summary);

    private sealed record Snapshot(
        WorkExecutionId Id,
        WorkItemId WorkItemId,
        WorkActorId ExecutorId,
        WorkActorKind ExecutorKind,
        int AttemptNumber,
        string? Provider,
        string? Model,
        int Version,
        DateTimeOffset StartedAt,
        DateTimeOffset? CompletedAt,
        DomainExecutionOutcome? Outcome,
        string? Summary);
}
