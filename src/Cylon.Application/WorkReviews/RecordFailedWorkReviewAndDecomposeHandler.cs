using Cylon.Application.WorkItems;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.WorkReviews;

public sealed class RecordFailedWorkReviewAndDecomposeHandler(
    IStore<WorkItem, WorkItemId> items,
    IStore<WorkExecution, WorkExecutionId> executions,
    IStore<WorkActor, WorkActorId> actors,
    IStore<WorkReview, WorkReviewId> reviews,
    IWorkItemHierarchyStore hierarchyStore,
    IEventSink eventSink) : ICommandHandler<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>
{
    public async Task<Result<WorkReviewId>> HandleAsync(
        RecordFailedWorkReviewAndDecomposeCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (command.Context is null)
            return Error.Validation("A mutation context is required.").ToFailureResult<WorkReviewId>();
        if (command.Children is null || command.Children.Length == 0
            || command.Children.Any(child => child is null || child.Id.Value == Guid.Empty
                || child.Id == command.WorkItemId || child.Dependencies is null || child.VerificationCriteria is null)
            || command.Children.Select(child => child.Id).Distinct().Count() != command.Children.Length)
            return Error.Validation("Unique child reference IDs and complete child specifications are required.")
                .ToFailureResult<WorkReviewId>();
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

        var ids = command.Children.ToDictionary(child => child.Id, _ => new WorkItemId(GuidFactory.New()));
        WorkItemId Resolve(WorkItemId id) => ids.GetValueOrDefault(id, id);
        var children = command.Children.Select(child => child with
        {
            Id = ids[child.Id],
            ParentId = Resolve(child.ParentId),
            Dependencies = child.Dependencies.Select(Resolve).ToArray()
        }).ToArray();
        var result = item.ReviewFailedExecutionAndDecompose(execution, reviewer, command.Cause,
            command.Recommendation, command.RecoveryReason, command.ResolutionIsClear, children,
            hierarchy, command.Context);
        if (!result.IsSuccessGetValue(out var recovered))
            return result.Error.ToFailureResult<WorkReviewId>();
        var addedChildren = hierarchyStore.AddRange(recovered.Item3);
        if (addedChildren.IsFailure)
            return addedChildren.Error.ToFailureResult<WorkReviewId>();
        var saved = await items.SaveAsync(item, cancellationToken);
        if (saved.IsFailure)
            return saved.Error.ToFailureResult<WorkReviewId>();
        var addedReview = reviews.Add(recovered.Item2);
        if (addedReview.IsFailure)
            return addedReview.Error.ToFailureResult<WorkReviewId>();
        eventSink.AddRange(recovered.Item4);
        return recovered.Item2.Id.ToResult();
    }
}
