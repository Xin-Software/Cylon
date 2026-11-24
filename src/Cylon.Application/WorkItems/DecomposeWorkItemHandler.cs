using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class DecomposeWorkItemHandler(
    IStore<WorkItem, WorkItemId> items,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<DecomposeWorkItemCommand, WorkItemIdsResponse>
{
    public async Task<Result<WorkItemIdsResponse>> HandleAsync(
        DecomposeWorkItemCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Children is null || command.Children.Length == 0
            || command.Children.Any(child => child is null || child.Id == Guid.Empty
                || child.Id == command.WorkItemId || child.Dependencies is null || child.VerificationCriteria is null)
            || command.Children.Select(child => child.Id).Distinct().Count() != command.Children.Length)
            return Error.Validation("Unique child reference IDs and complete child specifications are required.")
                .ToFailureResult<WorkItemIdsResponse>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemIdsResponse>();
        var itemResult = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkItemIdsResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemIdsResponse>();
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkItemIdsResponse>();

        var ids = command.Children.ToDictionary(child => child.Id, _ => GuidFactory.New());
        Guid Resolve(Guid id) => ids.GetValueOrDefault(id, id);
        var specifications = command.Children.Select(child => child with
        {
            Id = ids[child.Id],
            ParentId = Resolve(child.ParentId),
            Dependencies = child.Dependencies.Select(Resolve).ToArray()
        }).ToArray();
        var childrenResult = specifications.ToDomain();
        if (!childrenResult.IsSuccessGetValue(out var children))
            return childrenResult.Error.ToFailureResult<WorkItemIdsResponse>();
        var result = item.Decompose(children, hierarchy, command.Context.ToDomain());
        if (!result.IsSuccessGetValue(out var decomposed))
            return result.Error.ToFailureResult<WorkItemIdsResponse>();
        var added = hierarchyStore.AddRange(decomposed.Item2);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkItemIdsResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemIdsResponse>();
        eventSink.AddRange(decomposed.Item3);
        return new WorkItemIdsResponse(decomposed.Item2.Select(child => child.Id.Value).ToArray()).ToResult();
    }
}
