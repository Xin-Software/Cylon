using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class SetWorkItemDependenciesHandler(
    IStore<WorkItem, WorkItemId> items, IWorkItemHierarchyStore hierarchyStore, IEventSink eventSink)
    : ICommandHandler<SetWorkItemDependenciesCommand, WorkItemId>
{
    public async Task<Result<WorkItemId>> HandleAsync(
        SetWorkItemDependenciesCommand command, CancellationToken cancellationToken = default)
    {
        if (command.Dependencies is null)
            return Error.Validation("Dependencies are required.").ToFailureResult<WorkItemId>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemId>();
        var loaded = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!loaded.IsSuccessGetValue(out var item))
            return loaded.Error.ToFailureResult<WorkItemId>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemId>();
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkItemId>();
        var result = item.SetDependencies(command.Dependencies, hierarchy, command.Context);
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<WorkItemId>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemId>();
        eventSink.AddRange(changed.Item2);
        return item.Id.ToResult();
    }
}
