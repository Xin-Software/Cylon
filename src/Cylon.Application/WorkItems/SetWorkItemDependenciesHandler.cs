using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class SetWorkItemDependenciesHandler(
    IStore<WorkItem, WorkItemId> items, IWorkItemHierarchyStore hierarchyStore, IEventSink eventSink)
    : ICommandHandler<SetWorkItemDependenciesCommand, WorkItemIdResponse>
{
    public async Task<Result<WorkItemIdResponse>> HandleAsync(
        SetWorkItemDependenciesCommand command, CancellationToken cancellationToken = default)
    {
        if (command.Dependencies is null)
            return Error.Validation("Dependencies are required.").ToFailureResult<WorkItemIdResponse>();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkItemIdResponse>();
        var loaded = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!loaded.IsSuccessGetValue(out var item))
            return loaded.Error.ToFailureResult<WorkItemIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkItemIdResponse>();
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkItemIdResponse>();
        var result = item.SetDependencies(
            Array.ConvertAll(command.Dependencies, static id => new WorkItemId(id)), hierarchy, command.Context.ToDomain());
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<WorkItemIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemIdResponse>();
        eventSink.AddRange(changed.Item2);
        return new WorkItemIdResponse(item.Id.Value).ToResult();
    }
}
