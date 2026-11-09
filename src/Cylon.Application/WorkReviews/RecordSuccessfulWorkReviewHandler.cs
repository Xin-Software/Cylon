using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkReviews;

public sealed class RecordSuccessfulWorkReviewHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<RecordSuccessfulWorkReviewCommand, WorkReviewId>
{
    public async Task<Result<WorkReviewId>> HandleAsync(
        RecordSuccessfulWorkReviewCommand command, CancellationToken cancellationToken = default)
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
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkReviewId>();
        var result = item.ReviewSuccessfulExecution(execution, reviewer, command.CriterionResults, hierarchy, command.Context);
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
