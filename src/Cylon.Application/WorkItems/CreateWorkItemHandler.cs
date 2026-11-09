using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class CreateWorkItemHandler(
    IStore<WorkItem, WorkItemId> workItemStore,
    IEventSink eventSink
) : ICommandHandler<CreateWorkItemCommand, WorkItemId>
{
    public Task<Result<WorkItemId>> HandleAsync(
        CreateWorkItemCommand command,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var creation = WorkItemMutations.Create(
            null,
            command.Title,
            command.Description,
            command.Kind,
            [],
            [],
            new WorkItemDependencyGraph([]),
            command.Context
        );
        if (!creation.IsSuccessGetValue(out var created))
            return Task.FromResult(creation.Error.ToFailureResult<WorkItemId>());

        var (workItem, events) = created;
        var addResult = workItemStore.Add(workItem);
        if (addResult.IsFailure)
            return Task.FromResult(addResult.Error.ToFailureResult<WorkItemId>());

        eventSink.AddRange(events);
        return Task.FromResult(Result<WorkItemId>.Success(workItem.Id));
    }
}
