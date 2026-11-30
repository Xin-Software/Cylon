using Cylon.Application.Contracts.WorkItems;
using Cylon.Domain.Plans;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkItems;

public sealed class CreateWorkItemHandler(
    IStore<WorkItem, WorkItemId> workItemStore,
    IEventSink eventSink
) : ICommandHandler<CreateWorkItemCommand, WorkItemIdResponse>
{
    public Task<Result<WorkItemIdResponse>> HandleAsync(
        CreateWorkItemCommand command,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var creation = WorkItemMutations.Create(
            null,
            command.Title,
            command.Description,
            command.Kind.ToDomain(),
            [],
            [],
            new WorkItemDependencyGraph([]),
            command.Context.ToDomain(),
            command.PlanId is { } planId ? new PlanId(planId) : null,
            command.Difficulty.ToDomain()
        );
        if (!creation.IsSuccessGetValue(out var created))
            return Task.FromResult(creation.Error.ToFailureResult<WorkItemIdResponse>());

        var (workItem, events) = created;
        var addResult = workItemStore.Add(workItem);
        if (addResult.IsFailure)
            return Task.FromResult(addResult.Error.ToFailureResult<WorkItemIdResponse>());

        eventSink.AddRange(events);
        return Task.FromResult(Result<WorkItemIdResponse>.Success(new(workItem.Id.Value)));
    }
}
