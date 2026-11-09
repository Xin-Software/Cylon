using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public sealed class CompleteWorkExecutionHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<CompleteWorkExecutionCommand, WorkExecutionId>
{
    public async Task<Result<WorkExecutionId>> HandleAsync(
        CompleteWorkExecutionCommand command, CancellationToken cancellationToken = default)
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
        if (!actor.IsActive)
            return Error.Validation("An active executor is required.").ToFailureResult<WorkExecutionId>();
        var executionResult = await executions.LoadAsync(command.ExecutionId, cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkExecutionId>();
        var completion = item.CompleteExecution(execution, actor, command.Outcome, command.Summary, command.Context);
        if (!completion.IsSuccessGetValue(out var completed))
            return completion.Error.ToFailureResult<WorkExecutionId>();
        var savedItem = await items.SaveAsync(item, cancellationToken);
        if (savedItem.IsFailure)
            return savedItem.Error.ToFailureResult<WorkExecutionId>();
        var savedExecution = await executions.SaveAsync(execution, cancellationToken);
        if (savedExecution.IsFailure)
            return savedExecution.Error.ToFailureResult<WorkExecutionId>();
        eventSink.AddRange(completed.Item3);
        return execution.Id.ToResult();
    }
}
