using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public sealed class RecoverWorkExecutionModelMismatchHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<RecoverWorkExecutionModelMismatchCommand, WorkExecutionIdResponse>
{
    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        RecoverWorkExecutionModelMismatchCommand command, CancellationToken cancellationToken = default)
    {
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkExecutionIdResponse>();
        if (command.Context?.Attribution is null || !Enum.IsDefined(command.Decision))
            return Error.Validation("A recovery decision and caller attribution are required.")
                .ToFailureResult<WorkExecutionIdResponse>();

        var itemResult = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkExecutionIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkExecutionIdResponse>();

        var executionId = new WorkExecutionId(command.ExecutionId);
        if (item.Status != WorkItemStatus.Blocked || item.CurrentExecutionId != executionId)
            return Error.Validation("The execution must match the item's blocked model mismatch.")
                .ToFailureResult<WorkExecutionIdResponse>();
        var executionResult = await executions.LoadAsync(executionId, cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkExecutionIdResponse>();

        var recovery = item.RecoverModelMismatch(
            execution, command.Decision == ModelMismatchRecoveryDecision.Review, command.Context.ToDomain());
        if (!recovery.IsSuccessGetValue(out var events))
            return recovery.Error.ToFailureResult<WorkExecutionIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkExecutionIdResponse>();
        eventSink.AddRange(events);
        return new WorkExecutionIdResponse(execution.Id.Value).ToResult();
    }
}
