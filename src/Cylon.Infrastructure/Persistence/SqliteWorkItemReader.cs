using System.Text.Json;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemReader(SqlitePersistenceContext context) : IWorkItemReadStore
{
    public Task<Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>> ReadPageAsync(
        int offset,
        int pageSize,
        WorkItemStatus? status,
        WorkItemKind? kind,
        WorkItemId? parentId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = context.WorkItems.AsNoTracking();
        if (status.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractInteger(item.Payload, "$.Status") == (int)status.Value);
        if (kind.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractInteger(item.Payload, "$.Kind") == (int)kind.Value);
        if (parentId.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractText(item.Payload, "$.ParentId.Value") == parentId.Value.Value.ToString());

        var totalCount = query.Count();
        var payloads = query
            .OrderByDescending(item =>
                SqliteDatabaseFunctions.JulianDay(
                    SqliteDatabaseFunctions.JsonExtractText(item.Payload, "$.CreatedAt")!))
            .ThenByDescending(item => EF.Functions.Collate(item.Id, "BINARY"))
            .Skip(offset)
            .Take(pageSize)
            .Select(item => item.Payload)
            .ToArray();
        var items = payloads.Select(payload => ToReadModel(Deserialize(payload))).ToArray();

        return Task.FromResult(Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>.Success(
            (totalCount, items)
        ));
    }

    private static StoredWorkItem Deserialize(string payload) =>
        JsonSerializer.Deserialize<StoredWorkItem>(payload)
        ?? throw new InvalidOperationException("The stored work item is invalid.");

    private static WorkItemReadModel ToReadModel(StoredWorkItem item) =>
        new(
            item.Id.Value,
            item.ParentId?.Value,
            item.Title,
            item.Description,
            item.Version,
            item.Status,
            item.Kind,
            item.Dependencies.Select(dependency => dependency.Value).ToArray(),
            item.VerificationCriteria
                .Select(criterion => new VerificationCriterionReadModel(
                    criterion.Id.Value,
                    criterion.Description,
                    criterion.VerificationMethod,
                    criterion.VerificationHint
                ))
                .ToArray(),
            item.CreatedAt,
            item.UpdatedAt,
            item.CurrentExecutionId?.Value,
            item.AttemptCount
        );

    private sealed record StoredWorkItem(
        WorkItemId Id,
        WorkItemId? ParentId,
        string Title,
        string Description,
        int Version,
        WorkItemStatus Status,
        WorkItemKind Kind,
        WorkItemId[] Dependencies,
        VerificationCriterion[] VerificationCriteria,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        WorkExecutionId? CurrentExecutionId = null,
        int AttemptCount = 0
    );
}
