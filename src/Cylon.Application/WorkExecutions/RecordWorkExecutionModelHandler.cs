using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkExecutions;

public sealed class RecordWorkExecutionModelHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IEventSink eventSink) : ICommandHandler<RecordWorkExecutionModelCommand, WorkExecutionIdResponse>
{
    public async Task<Result<WorkExecutionIdResponse>> HandleAsync(
        RecordWorkExecutionModelCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkExecutionIdResponse>();
        if (command.Context?.Attribution is null)
            return Error.Validation("Caller attribution is required.").ToFailureResult<WorkExecutionIdResponse>();
        var workItem = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!workItem.IsSuccessGetValue(out var item))
            return workItem.Error.ToFailureResult<WorkExecutionIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkExecutionIdResponse>();
        var workExecution = await executions.LoadAsync(new WorkExecutionId(command.ExecutionId), cancellationToken);
        if (!workExecution.IsSuccessGetValue(out var execution))
            return workExecution.Error.ToFailureResult<WorkExecutionIdResponse>();

        var evidence = item.RecordExecutionModel(execution, command.ActualModel, command.Context.ToDomain());
        if (!evidence.IsSuccessGetValue(out var events))
            return evidence.Error.ToFailureResult<WorkExecutionIdResponse>();
        if (events.Length != 0)
        {
            var saved = await executions.SaveAsync(execution, cancellationToken);
            if (saved.IsFailure)
                return saved.Error.ToFailureResult<WorkExecutionIdResponse>();
            eventSink.AddRange(events);
        }
        return new WorkExecutionIdResponse(execution.Id.Value).ToResult();
    }
}
