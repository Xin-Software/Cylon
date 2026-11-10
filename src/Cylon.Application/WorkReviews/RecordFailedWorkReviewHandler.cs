using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using RecordFailedWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewCommand;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;

namespace Cylon.Application.WorkReviews;

public sealed class RecordFailedWorkReviewHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IEventSink eventSink) : ICommandHandler<RecordFailedWorkReviewCommand, WorkReviewIdResponse>
{
    public async Task<Result<WorkReviewIdResponse>> HandleAsync(
        RecordFailedWorkReviewCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkReviewIdResponse>();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkReviewIdResponse>();
        var itemResult = await items.LoadAsync(new WorkItemId(command.WorkItemId), cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkReviewIdResponse>();
        var concurrencyError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion, item.Version);
        if (concurrencyError is not null)
            return concurrencyError.ToFailureResult<WorkReviewIdResponse>();
        var executionResult = await executions.LoadAsync(new WorkExecutionId(command.ExecutionId), cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkReviewIdResponse>();
        var actorResult = await actors.LoadAsync(new WorkActorId(command.Context.ActorId), cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var reviewer))
            return actorResult.Error.ToFailureResult<WorkReviewIdResponse>();
        var result = item.ReviewFailedExecution(execution, reviewer, command.RecoveryDecision.ToDomain(),
            command.Cause, command.Recommendation, command.RecoveryReason, command.Context.ToDomain());
        if (!result.IsSuccessGetValue(out var reviewed))
            return result.Error.ToFailureResult<WorkReviewIdResponse>();
        var added = reviews.Add(reviewed.Item2);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkReviewIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkReviewIdResponse>();
        eventSink.AddRange(reviewed.Item3);
        return new WorkReviewIdResponse(reviewed.Item2.Id.Value).ToResult();
    }
}
