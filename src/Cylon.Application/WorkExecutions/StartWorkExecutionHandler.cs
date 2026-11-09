using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public sealed class StartWorkExecutionHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<StartWorkExecutionCommand, WorkExecutionId>
{
    public async Task<Result<WorkExecutionId>> HandleAsync(
        StartWorkExecutionCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkExecutionId>();
        var itemResult = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionId>();
        var actorResult = await actors.LoadAsync(command.Context.ActorId, cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var actor))
            return actorResult.Error.ToFailureResult<WorkExecutionId>();
        var dependencies = new List<WorkItem>();
        foreach (var id in item.Dependencies)
        {
            var dependency = await items.LoadAsync(id, cancellationToken);
            if (!dependency.IsSuccessGetValue(out var loaded))
                return dependency.Error.ToFailureResult<WorkExecutionId>();
            dependencies.Add(loaded);
        }
        var start = item.StartExecution(actor, dependencies, command.Provider, command.Model, command.Context);
        if (!start.IsSuccessGetValue(out var started))
            return start.Error.ToFailureResult<WorkExecutionId>();
        var (_, execution, events) = started;
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkExecutionId>();
        var added = executions.Add(execution);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkExecutionId>();
        eventSink.AddRange(events);
        return execution.Id.ToResult();
    }
}
