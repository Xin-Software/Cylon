using System.Runtime.CompilerServices;
using System.Text.Json;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Application.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemStore(SqliteTransaction transaction)
    : IStore<WorkItem, WorkItemId>, IWorkItemHierarchyStore
{
    private readonly ConditionalWeakTable<WorkItem, LoadProvenance> _loadedItems = new();

    public Result<Unit> Add(WorkItem item) => AddRange([item]);

    public Result<Unit> AddRange(WorkItem[] items)
    {
        if (!transaction.IsActive)
            return Error.Validation("A work item can only be added inside a unit of work.").ToFailureResult<Unit>();
        if (items is null || items.Any(item => item is null))
            return Error.Validation("Complete work items are required.").ToFailureResult<Unit>();
        if (items.Any(item => GetCurrent(item.Id) is not null))
            return Error.Business("A work item already exists.").ToFailureResult<Unit>();
        if (items.Any(item => item.Version != 1 || item.Status != WorkItemStatus.Backlog || item.UpdatedAt is not null))
            return Error.Validation("A new work item must have its initial state.").ToFailureResult<Unit>();

        var all = ReadAll().Concat(items).ToArray();
        var hierarchy = WorkItemHierarchySnapshot.Create(all, all.Select(item => item.Id));
        if (hierarchy.IsFailure)
            return hierarchy.Error.ToFailureResult<Unit>();
        foreach (var item in items)
        {
            var copy = WorkItemSnapshot.Copy(item);
            if (copy.IsFailure)
                return copy.Error.ToFailureResult<Unit>();

            using var command = transaction.Command("INSERT INTO work_items (id, version, payload) VALUES ($id, $version, $payload)");
            command.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            command.Parameters.AddWithValue("$version", item.Version);
            command.Parameters.AddWithValue("$payload", Serialize(copy.Value!));
            command.ExecuteNonQuery();
        }
        foreach (var item in items)
            WriteDependencies(item);
        return Result<Unit>.Success(Unit.Value);
    }

    public Task<Result<WorkItemHierarchySnapshot>> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("A hierarchy read requires an active unit of work.")
                .ToFailureResult<WorkItemHierarchySnapshot>());
        var all = ReadAll();
        return Task.FromResult(WorkItemHierarchySnapshot.Create(all, all.Select(item => item.Id)));
    }

    public Task<Result<WorkItem>> LoadAsync(WorkItemId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var item = GetCurrent(id);
        if (item is null)
            return Task.FromResult(Error.NotFound(nameof(WorkItem), id.ToString()).ToFailureResult<WorkItem>());
        _loadedItems.Add(item, new LoadProvenance(item));
        return Task.FromResult(item.ToResult());
    }

    public Task<Result<Unit>> SaveAsync(WorkItem item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("A work item can only be saved inside a unit of work.").ToFailureResult<Unit>());
        if (!_loadedItems.TryGetValue(item, out var provenance))
            return Task.FromResult(Error.Validation("Only a work item loaded from this store can be saved.").ToFailureResult<Unit>());

        var current = GetCurrent(item.Id);
        if (current is null)
            return Task.FromResult(Error.NotFound(nameof(WorkItem), item.Id.ToString()).ToFailureResult<Unit>());
        var expected = transaction.TryGetSavedItem(provenance, out var saved) ? saved! : provenance.Snapshot;
        if (!HasSameState(current, expected))
            return Task.FromResult(new ConcurrencyError("The work item changed after it was loaded.")
                .ToFailureResult<Unit>());
        if (HasSameState(item, expected))
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        if (provenance.Version == int.MaxValue || item.Version != provenance.Version + 1)
            return Task.FromResult(Error.Validation("A changed work item must increase its version once.").ToFailureResult<Unit>());

        var graphResult = ValidateDependencyGraph(item);
        if (graphResult.IsFailure)
            return Task.FromResult(graphResult.Error.ToFailureResult<Unit>());
        var copy = WorkItemSnapshot.Copy(item);
        if (copy.IsFailure)
            return Task.FromResult(copy.Error.ToFailureResult<Unit>());

        using var command = transaction.Command("""
            UPDATE work_items SET version = $version, payload = $payload
            WHERE id = $id AND version = $expectedVersion AND payload = $expectedPayload
            """);
        command.Parameters.AddWithValue("$id", item.Id.Value.ToString());
        command.Parameters.AddWithValue("$version", item.Version);
        command.Parameters.AddWithValue("$payload", Serialize(copy.Value!));
        command.Parameters.AddWithValue("$expectedVersion", current.Version);
        command.Parameters.AddWithValue("$expectedPayload", Serialize(current));
        if (command.ExecuteNonQuery() != 1)
            return Task.FromResult(new ConcurrencyError("The work item changed after it was loaded.")
                .ToFailureResult<Unit>());

        using var delete = transaction.Command("DELETE FROM work_item_dependencies WHERE work_item_id = $id");
        delete.Parameters.AddWithValue("$id", item.Id.Value.ToString());
        delete.ExecuteNonQuery();
        WriteDependencies(item);
        transaction.SetSavedItem(provenance, copy.Value!);
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    private WorkItem? GetCurrent(WorkItemId id)
    {
        using var command = transaction.Command("SELECT id, version, payload FROM work_items WHERE id = $id");
        command.Parameters.AddWithValue("$id", id.Value.ToString());
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadItem(reader) : null;
    }

    private Result<Unit> ValidateDependencyGraph(WorkItem item)
    {
        var items = ReadAll().Where(existing => existing.Id != item.Id).Append(item).ToArray();
        var hierarchy = WorkItemHierarchySnapshot.Create(items, items.Select(existing => existing.Id));
        return hierarchy.IsFailure ? hierarchy.Error.ToFailureResult<Unit>() : Result<Unit>.Success();
    }

    private WorkItem[] ReadAll()
    {
        using var command = transaction.Command("SELECT id, version, payload FROM work_items");
        using var reader = command.ExecuteReader();
        var items = new List<WorkItem>();
        while (reader.Read())
        {
            items.Add(ReadItem(reader));
        }
        return items.ToArray();
    }

    private static WorkItem ReadItem(Microsoft.Data.Sqlite.SqliteDataReader reader)
    {
        var item = Deserialize(reader.GetString(2));
        if (item.Id.Value.ToString() != reader.GetString(0) || item.Version != reader.GetInt32(1))
            throw new InvalidOperationException("The stored work item identity or version is invalid.");
        return item;
    }

    private void WriteDependencies(WorkItem item)
    {
        foreach (var dependency in item.Dependencies)
        {
            using var command = transaction.Command("INSERT INTO work_item_dependencies (work_item_id, dependency_id) VALUES ($id, $dependency)");
            command.Parameters.AddWithValue("$id", item.Id.Value.ToString());
            command.Parameters.AddWithValue("$dependency", dependency.Value.ToString());
            command.ExecuteNonQuery();
        }
    }

    private static string Serialize(WorkItem item) => JsonSerializer.Serialize(new StoredWorkItem(
        item.Id, item.ParentId, item.Title, item.Description, item.Version, item.Status, item.Kind,
        item.Dependencies, item.VerificationCriteria, item.CreatedAt, item.UpdatedAt,
        item.CurrentExecutionId, item.AttemptCount));

    private static WorkItem Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<StoredWorkItem>(payload)
            ?? throw new InvalidOperationException("The stored work item is invalid.");
        var result = WorkItem.New(data.Id, data.ParentId, data.Title, data.Description, data.Version,
            data.Status, data.Kind, data.Dependencies, data.VerificationCriteria, data.CreatedAt, data.UpdatedAt,
            data.CurrentExecutionId, data.AttemptCount);
        return result.Value ?? throw new InvalidOperationException("The stored work item is invalid.");
    }

    private static bool HasSameState(WorkItem first, WorkItem second) =>
        first.Id == second.Id && first.ParentId == second.ParentId
        && first.Title == second.Title && first.Description == second.Description
        && first.Version == second.Version && first.Status == second.Status && first.Kind == second.Kind
        && first.Dependencies.SequenceEqual(second.Dependencies)
        && first.VerificationCriteria.SequenceEqual(second.VerificationCriteria)
        && first.CreatedAt == second.CreatedAt && first.UpdatedAt == second.UpdatedAt
        && first.CurrentExecutionId == second.CurrentExecutionId && first.AttemptCount == second.AttemptCount;

    private sealed class LoadProvenance(WorkItem snapshot)
    {
        public int Version { get; } = snapshot.Version;
        public WorkItem Snapshot { get; } = WorkItemSnapshot.Copy(snapshot).Value!;
    }

    private sealed record StoredWorkItem(
        WorkItemId Id, WorkItemId? ParentId, string Title, string Description, int Version,
        WorkItemStatus Status, WorkItemKind Kind, WorkItemId[] Dependencies,
        VerificationCriterion[] VerificationCriteria, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt,
        // Old v1 payloads omit metadata; WorkItem.New validates these defaults against each status.
        WorkExecutionId? CurrentExecutionId = null, int AttemptCount = 0);
}
