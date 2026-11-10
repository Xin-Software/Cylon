using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using RecordFailedWorkReviewAndDecomposeCommand =
    Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewAndDecomposeCommand;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;

namespace Cylon.Application.WorkReviews;

public sealed class RecordFailedWorkReviewAndDecomposeHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>
{
    public async Task<Result<WorkReviewIdResponse>> HandleAsync(
        RecordFailedWorkReviewAndDecomposeCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var versionError = WorkItemConcurrency.ValidateExpectedVersion(command.ExpectedVersion);
        if (versionError is not null)
            return versionError.ToFailureResult<WorkReviewIdResponse>();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkReviewIdResponse>();
        if (command.Children is null || command.Children.Length == 0
            || command.Children.Any(child => child is null || child.Id == Guid.Empty
                || child.Id == command.WorkItemId || child.Dependencies is null || child.VerificationCriteria is null)
            || command.Children.Select(child => child.Id).Distinct().Count() != command.Children.Length)
            return Error.Validation("Unique child reference IDs and complete child specifications are required.")
                .ToFailureResult<WorkReviewIdResponse>();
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

        var specifications = Array.ConvertAll(command.Children, static child => child.ToDomain()!);
        var ids = specifications.ToDictionary(child => child.Id, _ => new WorkItemId(GuidFactory.New()));
        WorkItemId Resolve(WorkItemId id) => ids.GetValueOrDefault(id, id);
        var children = specifications.Select(child => child with
        {
            Id = ids[child.Id],
            ParentId = Resolve(child.ParentId),
            Dependencies = child.Dependencies.Select(Resolve).ToArray()
        }).ToArray();
        var result = item.ReviewFailedExecutionAndDecompose(execution, reviewer, command.Cause,
            command.Recommendation, command.RecoveryReason, command.ResolutionIsClear, children,
            hierarchy, command.Context.ToDomain());
        if (!result.IsSuccessGetValue(out var recovered))
            return result.Error.ToFailureResult<WorkReviewIdResponse>();
        var addedChildren = hierarchyStore.AddRange(recovered.Item3);
        if (addedChildren.IsFailure)
            return addedChildren.Error.ToFailureResult<WorkReviewIdResponse>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkReviewIdResponse>();
        var addedReview = reviews.Add(recovered.Item2);
        if (addedReview.IsFailure)
            return addedReview.Error.ToFailureResult<WorkReviewIdResponse>();
        eventSink.AddRange(recovered.Item4);
        return new WorkReviewIdResponse(recovered.Item2.Id.Value).ToResult();
    }
}
