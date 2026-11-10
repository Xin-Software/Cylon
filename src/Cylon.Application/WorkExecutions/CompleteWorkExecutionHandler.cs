using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using CompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;

namespace Cylon.Application.WorkExecutions;

public sealed class CompleteWorkExecutionHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<CompleteWorkExecutionCommand, WorkExecutionIdResponse>
{
    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        CompleteWorkExecutionCommand command, CancellationToken cancellationToken = default)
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
        var executionResult = await executions.LoadAsync(new WorkExecutionId(command.ExecutionId), cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var completion = item.CompleteExecution(
            execution, actor, command.Outcome.ToDomain(), command.Summary, command.Context.ToDomain());
        if (!completion.IsSuccessGetValue(out var completed))
            return completion.Error.ToFailureResult<WorkExecutionIdResponse>();
        var savedItem = await items.SaveAsync(item, cancellationToken);
        if (savedItem.IsFailure)
            return savedItem.Error.ToFailureResult<WorkExecutionIdResponse>();
        var savedExecution = await executions.SaveAsync(execution, cancellationToken);
        if (savedExecution.IsFailure)
            return savedExecution.Error.ToFailureResult<WorkExecutionIdResponse>();
        eventSink.AddRange(completed.Item3);
        return new WorkExecutionIdResponse(execution.Id.Value).ToResult();
    }
}
