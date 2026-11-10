using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using RecordSuccessfulWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordSuccessfulWorkReviewCommand;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;

namespace Cylon.Application.WorkReviews;

public sealed class RecordSuccessfulWorkReviewHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>
{
    public async Task<Result<WorkReviewIdResponse>> HandleAsync(
        RecordSuccessfulWorkReviewCommand command, CancellationToken cancellationToken = default)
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
        var hierarchyResult = await hierarchyStore.LoadAsync(cancellationToken);
        if (!hierarchyResult.IsSuccessGetValue(out var hierarchy))
            return hierarchyResult.Error.ToFailureResult<WorkReviewIdResponse>();
        var criterionResults = command.CriterionResults is null
            ? null!
            : Array.ConvertAll(command.CriterionResults, static criterion => criterion.ToDomain()!);
        var result = item.ReviewSuccessfulExecution(
            execution, reviewer, criterionResults, hierarchy, command.Context.ToDomain());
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
