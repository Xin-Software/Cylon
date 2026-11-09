using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class DecomposeWorkItemHandler(
    IStore<WorkItem, WorkItemId> items,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<DecomposeWorkItemCommand, WorkItemId[]>
{
    public async Task<Result<WorkItemId[]>> HandleAsync(
        DecomposeWorkItemCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Children is null || command.Children.Length == 0
            || command.Children.Any(child => child is null || child.Id.Value == Guid.Empty
                || child.Id == command.WorkItemId || child.Dependencies is null || child.VerificationCriteria is null)
            || command.Children.Select(child => child.Id).Distinct().Count() != command.Children.Length)
            return Error.Validation("Unique child reference IDs and complete child specifications are required.")
                .ToFailureResult<WorkItemId[]>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemId[]>();
        var itemResult = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkItemId[]>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemId[]>();
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkItemId[]>();

        var ids = command.Children.ToDictionary(child => child.Id, _ => new WorkItemId(GuidFactory.New()));
        WorkItemId Resolve(WorkItemId id) => ids.GetValueOrDefault(id, id);
        var children = command.Children.Select(child => child with
        {
            Id = ids[child.Id],
            ParentId = Resolve(child.ParentId),
            Dependencies = child.Dependencies.Select(Resolve).ToArray()
        }).ToArray();
        var result = item.Decompose(children, hierarchy, command.Context);
        if (!result.IsSuccessGetValue(out var decomposed))
            return result.Error.ToFailureResult<WorkItemId[]>();
        var added = hierarchyStore.AddRange(decomposed.Item2);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkItemId[]>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemId[]>();
        eventSink.AddRange(decomposed.Item3);
        return decomposed.Item2.Select(child => child.Id).ToArray().ToResult();
    }
}
