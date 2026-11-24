using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using CompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;

namespace Cylon.Application.WorkExecutions;

public sealed class CompleteWorkExecutionHandler(
    IStore<WorkItem, WorkItemId> items,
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
        if (command.ModelMismatch && !command.ExpectedVersion.HasValue)
            return Error.Validation("An expected item version is required for model mismatch completion.")
                .ToFailureResult<WorkExecutionIdResponse>();
        if (command.Context?.Attribution is null)
            return Error.Validation("Caller attribution is required.").ToFailureResult<WorkExecutionIdResponse>();
        var itemResult = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkExecutionIdResponse>();
        var executionResult = await executions.LoadAsync(new WorkExecutionId(command.ExecutionId), cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var completion = item.CompleteExecution(
            execution, command.Outcome.ToDomain(), command.Summary, command.Context.ToDomain(), command.ActualModel,
            command.ModelMismatch);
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
