using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkReviews;

public static class WorkRecoveryOperations
{
    public static Result<(WorkItem, WorkReview, WorkItem[], Event[])> ReviewFailedExecutionAndDecompose(
        this WorkItem item,
        WorkExecution execution,
        WorkActor reviewer,
        string cause,
        string recommendation,
        string recoveryReason,
        bool resolutionIsClear,
        IEnumerable<WorkItemChildSpecification> children,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        var contextError = WorkReviewOperations.ValidateContext(item, execution, reviewer, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        return ReviewFailedExecutionAndDecomposeCore(item, execution, reviewer, cause, recommendation,
            recoveryReason, resolutionIsClear, children, hierarchy, context);
    }

    public static Result<(WorkItem, WorkReview, WorkItem[], Event[])> ReviewFailedExecutionAndDecompose(
        this WorkItem item,
        WorkExecution execution,
        string cause,
        string recommendation,
        string recoveryReason,
        bool resolutionIsClear,
        IEnumerable<WorkItemChildSpecification> children,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        var contextError = WorkReviewOperations.ValidateCallerContext(item, execution, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        return ReviewFailedExecutionAndDecomposeCore(item, execution, null, cause, recommendation,
            recoveryReason, resolutionIsClear, children, hierarchy, context);
    }

    private static Result<(WorkItem, WorkReview, WorkItem[], Event[])> ReviewFailedExecutionAndDecomposeCore(
        WorkItem item,
        WorkExecution execution,
        WorkActor? reviewer,
        string cause,
        string recommendation,
        string recoveryReason,
        bool resolutionIsClear,
        IEnumerable<WorkItemChildSpecification> children,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        if (execution.Outcome is not (WorkExecutionOutcome.Failed or WorkExecutionOutcome.Abandoned))
            return Error.Validation("Recovery decomposition requires a failed or abandoned execution.")
                .ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        if (!resolutionIsClear || string.IsNullOrWhiteSpace(cause)
            || string.IsNullOrWhiteSpace(recommendation) || string.IsNullOrWhiteSpace(recoveryReason))
            return Error.Validation("Recovery decomposition requires a clear resolution, cause, recommendation, and reason.")
                .ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        if (children is null || hierarchy is null)
            return Error.Validation("Recovery child specifications and an authoritative hierarchy are required.")
                .ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        var supplied = children.ToArray();
        if (supplied.Length == 0 || supplied.Any(child => child is null || child.ParentId != item.Id))
            return Error.Validation("Recovery requires at least one child directly parented by the reviewed item.")
                .ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();

        var created = new List<WorkItem>();
        foreach (var child in supplied)
        {
            var childResult = WorkItem.New(child.Id, item.Id, child.Title, child.Description, 1,
                WorkItemStatus.Backlog, child.Kind, child.Dependencies, child.VerificationCriteria,
                context.Now, null, null, 0, item.PlanId);
            if (!childResult.IsSuccessGetValue(out var createdChild))
                return childResult.Error.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
            created.Add(createdChild);
        }
        var createdChildren = created.ToArray();
        var recoveryChildIds = createdChildren.Select(child => child.Id).ToArray();
        var oldDependencies = item.Dependencies;
        var preparedResult = item.PrepareState(item.CurrentState with
        {
            Status = WorkItemStatus.Ready,
            CurrentExecutionId = null,
            Dependencies = [.. oldDependencies, .. recoveryChildIds],
            UpdatedAt = context.Now
        });
        if (!preparedResult.IsSuccessGetValue(out var prepared))
            return preparedResult.Error.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();
        var graphResult = hierarchy.ValidateDecomposition(item, createdChildren, prepared);
        if (graphResult.IsFailure)
            return graphResult.Error.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();

        var snapshots = item.VerificationCriteria.Select(criterion => new WorkReviewCriterionResult(
            criterion.Id, criterion.Description, criterion.VerificationMethod, criterion.VerificationHint, null))
            .ToArray();
        var reviewId = new WorkReviewId(GuidFactory.New());
        var reviewResult = context.Attribution is not null
            ? WorkReview.NewCaller(reviewId, item.Id, execution.Id, execution.LegacyExecutorId,
                context.Attribution, execution.Outcome.Value, WorkReviewVerdict.Failed, snapshots,
                cause, recommendation, WorkRecoveryDecision.Decompose, recoveryReason, 1,
                context.Now, recoveryChildIds)
            : reviewer is not null && execution.LegacyExecutorId.HasValue
                ? WorkReview.New(reviewId, item.Id, execution.Id, execution.LegacyExecutorId.Value,
                    reviewer.Id, execution.LegacyExecutorId.Value == reviewer.Id, execution.Outcome.Value,
                    WorkReviewVerdict.Failed, snapshots, cause, recommendation,
                    WorkRecoveryDecision.Decompose, recoveryReason, 1, context.Now, recoveryChildIds)
                : Error.Validation("A review requires caller attribution or legacy reviewer identities.")
                    .ToFailureResult<WorkReview>();
        if (!reviewResult.IsSuccessGetValue(out var review))
            return reviewResult.Error.ToFailureResult<(WorkItem, WorkReview, WorkItem[], Event[])>();

        item.ApplyPreparedState(prepared);
        Event[] events =
        [
            new WorkReviewRecorded(review, context),
            new WorkItemReviewRecorded(item, review, context),
            new WorkItemDecomposed(item, createdChildren, context),
            .. createdChildren.Select(child => new WorkItemCreated(child, context)),
            new WorkItemDependenciesChanged(item, context, oldDependencies, item.Dependencies)
        ];
        return (item, review, createdChildren, events).ToResult();
    }
}
