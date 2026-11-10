using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using StartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;

namespace Cylon.Application.WorkExecutions;

public sealed class StartWorkExecutionHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<StartWorkExecutionCommand, WorkExecutionIdResponse>
{
    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        StartWorkExecutionCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkExecutionIdResponse>();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkExecutionIdResponse>();
        var itemResult = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkExecutionIdResponse>();
        var actorResult = await actors.LoadAsync(new WorkActorId(command.Context.ActorId), cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var actor))
            return actorResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var dependencies = new List<WorkItem>();
        foreach (var id in item.Dependencies)
        {
            var dependency = await items.LoadAsync(id, cancellationToken);
            if (!dependency.IsSuccessGetValue(out var loaded))
                return dependency.Error.ToFailureResult<WorkExecutionIdResponse>();
            dependencies.Add(loaded);
        }
        var start = item.StartExecution(actor, dependencies, command.Provider, command.Model, command.Context.ToDomain());
        if (!start.IsSuccessGetValue(out var started))
            return start.Error.ToFailureResult<WorkExecutionIdResponse>();
        var (_, execution, events) = started;
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkExecutionIdResponse>();
        var added = executions.Add(execution);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkExecutionIdResponse>();
        eventSink.AddRange(events);
        return new WorkExecutionIdResponse(execution.Id.Value).ToResult();
    }
}
