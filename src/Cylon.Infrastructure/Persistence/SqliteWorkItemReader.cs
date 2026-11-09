using System.Text.Json;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemReader(SqliteDatabase database) : IWorkItemReadStore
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

        using var connection = database.Open();
        var filters = new List<string>();
        if (status.HasValue)
            filters.Add("json_extract(payload, '$.Status') = $status");
        if (kind.HasValue)
            filters.Add("json_extract(payload, '$.Kind') = $kind");
        if (parentId.HasValue)
            filters.Add("json_extract(payload, '$.ParentId.Value') = $parentId");
        var whereClause = filters.Count == 0 ? "" : $"WHERE {string.Join(" AND ", filters)}";

        using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM work_items {whereClause}";
        AddFilterParameters(countCommand, status, kind, parentId);
        var totalCount = Convert.ToInt32(countCommand.ExecuteScalar());

        using var pageCommand = connection.CreateCommand();
        pageCommand.CommandText = $"""
            SELECT payload FROM work_items
            {whereClause}
            ORDER BY julianday(json_extract(payload, '$.CreatedAt')) DESC, id COLLATE BINARY DESC
            LIMIT $pageSize OFFSET $offset
            """;
        AddFilterParameters(pageCommand, status, kind, parentId);
        pageCommand.Parameters.AddWithValue("$pageSize", pageSize);
        pageCommand.Parameters.AddWithValue("$offset", offset);

        using var reader = pageCommand.ExecuteReader();
        var items = new List<WorkItemReadModel>(pageSize);
        while (reader.Read())
            items.Add(ToReadModel(Deserialize(reader.GetString(0))));

        return Task.FromResult(Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>.Success(
            (totalCount, items)
        ));
    }

    private static void AddFilterParameters(
        Microsoft.Data.Sqlite.SqliteCommand command,
        WorkItemStatus? status,
        WorkItemKind? kind,
        WorkItemId? parentId
    )
    {
        if (status.HasValue)
            command.Parameters.AddWithValue("$status", (int)status.Value);
        if (kind.HasValue)
            command.Parameters.AddWithValue("$kind", (int)kind.Value);
        if (parentId.HasValue)
            command.Parameters.AddWithValue("$parentId", parentId.Value.Value.ToString());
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
