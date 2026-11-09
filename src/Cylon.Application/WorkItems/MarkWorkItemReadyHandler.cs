using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class MarkWorkItemReadyHandler(IStore<WorkItem, WorkItemId> items, IEventSink eventSink)
    : ICommandHandler<MarkWorkItemReadyCommand, WorkItemId>
{
    public async Task<Result<WorkItemId>> HandleAsync(
        MarkWorkItemReadyCommand command, CancellationToken cancellationToken = default)
    {
        var loaded = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!loaded.IsSuccessGetValue(out var item))
            return loaded.Error.ToFailureResult<WorkItemId>();
        var result = item.MarkReady(command.Context);
        if (!result.IsSuccessGetValue(out var changed))
            return result.Error.ToFailureResult<WorkItemId>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkItemId>();
        eventSink.AddRange(changed.Item2);
        return item.Id.ToResult();
    }
}
