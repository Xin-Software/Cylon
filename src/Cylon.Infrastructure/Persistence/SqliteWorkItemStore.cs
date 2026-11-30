using System.Runtime.CompilerServices;
using System.Text.Json;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemStore(SqliteTransaction transaction)
    : IStore<WorkItem, WorkItemId>, IWorkItemHierarchyStore
{
    private readonly ConditionalWeakTable<WorkItem, LoadProvenance> _loadedItems = new();
    private SqlitePersistenceContext Context => transaction.Context;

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
            Context.WorkItems.Add(new WorkItemModel
            {
                Id = item.Id.Value.ToString(),
                Version = item.Version,
                Payload = Serialize(copy.Value!)
            });
        }
        Context.SaveChanges();
        foreach (var item in items)
            WriteDependencies(item);
        Context.SaveChanges();
        return Result<Unit>.Success();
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
        var model = Context.WorkItems.AsNoTracking().SingleOrDefault(item => item.Id == id.Value.ToString());
        if (model is null)
            return Task.FromResult(Error.NotFound(nameof(WorkItem), id.ToString()).ToFailureResult<WorkItem>());
        var item = ReadItem(model);
        _loadedItems.Add(item, new LoadProvenance(item, model.Payload));
        return Task.FromResult(item.ToResult());
    }

    public Task<Result<Unit>> SaveAsync(WorkItem item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("A work item can only be saved inside a unit of work.").ToFailureResult<Unit>());
        if (!_loadedItems.TryGetValue(item, out var provenance))
            return Task.FromResult(Error.Validation("Only a work item loaded from this store can be saved.").ToFailureResult<Unit>());

        var currentModel = Context.WorkItems.AsNoTracking()
            .SingleOrDefault(model => model.Id == item.Id.Value.ToString());
        if (currentModel is null)
            return Task.FromResult(Error.NotFound(nameof(WorkItem), item.Id.ToString()).ToFailureResult<Unit>());
        ReadItem(currentModel);
        var expected = transaction.TryGetSavedItem(provenance, out var saved) ? saved! : provenance.Snapshot;
        var expectedPayload = transaction.SavedSnapshot(provenance, provenance.Payload);
        if (currentModel.Version != expected.Version || currentModel.Payload != expectedPayload)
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
        var payload = Serialize(copy.Value!);
        var updated = Context.WorkItems.Where(model => model.Id == item.Id.Value.ToString()
                && model.Version == expected.Version && model.Payload == expectedPayload)
            .ExecuteUpdate(setters => setters
                .SetProperty(model => model.Version, item.Version)
                .SetProperty(model => model.Payload, payload));
        if (updated != 1)
            return Task.FromResult(new ConcurrencyError("The work item changed after it was loaded.")
                .ToFailureResult<Unit>());

        Context.WorkItemDependencies.Where(dependency => dependency.WorkItemId == item.Id.Value.ToString())
            .ExecuteDelete();
        WriteDependencies(item);
        Context.SaveChanges();
        transaction.SetSavedItem(provenance, copy.Value!);
        transaction.SetSavedSnapshot(provenance, payload);
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    private WorkItem? GetCurrent(WorkItemId id)
    {
        var model = Context.WorkItems.AsNoTracking().SingleOrDefault(item => item.Id == id.Value.ToString());
        return model is null ? null : ReadItem(model);
    }

    private Result<Unit> ValidateDependencyGraph(WorkItem item)
    {
        var items = ReadAll().Where(existing => existing.Id != item.Id).Append(item).ToArray();
        var hierarchy = WorkItemHierarchySnapshot.Create(items, items.Select(existing => existing.Id));
        return hierarchy.IsFailure ? hierarchy.Error.ToFailureResult<Unit>() : Result<Unit>.Success();
    }

    private WorkItem[] ReadAll() =>
        Context.WorkItems.AsNoTracking().ToArray().Select(ReadItem).ToArray();

    private static WorkItem ReadItem(WorkItemModel model)
    {
        var item = Deserialize(model.Payload);
        if (item.Id.Value.ToString() != model.Id || item.Version != model.Version)
            throw new InvalidOperationException("The stored work item identity or version is invalid.");
        return item;
    }

    private void WriteDependencies(WorkItem item) =>
        Context.WorkItemDependencies.AddRange(item.Dependencies.Select(dependency => new WorkItemDependencyModel
        {
            WorkItemId = item.Id.Value.ToString(),
            DependencyId = dependency.Value.ToString()
        }));

    private static string Serialize(WorkItem item) => JsonSerializer.Serialize(new StoredWorkItem(
        item.Id, item.ParentId, item.Title, item.Description, item.Version, item.Status, item.Kind,
        item.Dependencies, item.VerificationCriteria, item.CreatedAt, item.UpdatedAt,
        item.CurrentExecutionId, item.AttemptCount, item.PlanId, item.Difficulty));

    internal static WorkItem Deserialize(string payload)
    {
        var data = JsonSerializer.Deserialize<StoredWorkItem>(payload)
            ?? throw new InvalidOperationException("The stored work item is invalid.");
        var result = WorkItem.New(data.Id, data.ParentId, data.Title, data.Description, data.Version,
            data.Status, data.Kind, data.Dependencies, data.VerificationCriteria, data.CreatedAt, data.UpdatedAt,
            data.CurrentExecutionId, data.AttemptCount, data.PlanId, data.Difficulty);
        return result.Value ?? throw new InvalidOperationException("The stored work item is invalid.");
    }

    private static bool HasSameState(WorkItem first, WorkItem second) =>
        first.Id == second.Id && first.ParentId == second.ParentId && first.PlanId == second.PlanId
        && first.Title == second.Title && first.Description == second.Description
        && first.Version == second.Version && first.Status == second.Status && first.Kind == second.Kind
        && first.Difficulty == second.Difficulty
        && first.Dependencies.SequenceEqual(second.Dependencies)
        && first.VerificationCriteria.SequenceEqual(second.VerificationCriteria)
        && first.CreatedAt == second.CreatedAt && first.UpdatedAt == second.UpdatedAt
        && first.CurrentExecutionId == second.CurrentExecutionId && first.AttemptCount == second.AttemptCount;

    private sealed class LoadProvenance(WorkItem snapshot, string payload)
    {
        public int Version { get; } = snapshot.Version;
        public WorkItem Snapshot { get; } = WorkItemSnapshot.Copy(snapshot).Value!;
        public string Payload { get; } = payload;
    }

    private sealed record StoredWorkItem(
        WorkItemId Id, WorkItemId? ParentId, string Title, string Description, int Version,
        WorkItemStatus Status, WorkItemKind Kind, WorkItemId[] Dependencies,
        VerificationCriterion[] VerificationCriteria, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt,
        WorkExecutionId? CurrentExecutionId = null, int AttemptCount = 0, Cylon.Domain.Plans.PlanId? PlanId = null,
        WorkItemDifficulty? Difficulty = null);
}
