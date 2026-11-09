using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkReviews;

public sealed class RecordFailedWorkReviewHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IEventSink eventSink) : ICommandHandler<RecordFailedWorkReviewCommand, WorkReviewId>
{
    public async Task<Result<WorkReviewId>> HandleAsync(
        RecordFailedWorkReviewCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkReviewId>();
        var itemResult = await items.LoadAsync(command.WorkItemId, cancellationToken);
        if (!itemResult.IsSuccessGetValue(out var item))
            return itemResult.Error.ToFailureResult<WorkReviewId>();
        var executionResult = await executions.LoadAsync(command.ExecutionId, cancellationToken);
        if (!executionResult.IsSuccessGetValue(out var execution))
            return executionResult.Error.ToFailureResult<WorkReviewId>();
        var actorResult = await actors.LoadAsync(command.Context.ActorId, cancellationToken);
        if (!actorResult.IsSuccessGetValue(out var reviewer))
            return actorResult.Error.ToFailureResult<WorkReviewId>();
        var result = item.ReviewFailedExecution(execution, reviewer, command.RecoveryDecision,
            command.Cause, command.Recommendation, command.RecoveryReason, command.Context);
        if (!result.IsSuccessGetValue(out var reviewed))
            return result.Error.ToFailureResult<WorkReviewId>();
        var added = reviews.Add(reviewed.Item2);
        if (added.IsFailure)
            return added.Error.ToFailureResult<WorkReviewId>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkReviewId>();
        eventSink.AddRange(reviewed.Item3);
        return reviewed.Item2.Id.ToResult();
    }
}
