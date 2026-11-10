using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkReviews;

public static class WorkReviewOperations
{
    public static Result<(WorkItem, WorkReview, Event[])> ReviewSuccessfulExecution(
        this WorkItem item,
        WorkExecution execution,
        WorkActor reviewer,
        IEnumerable<WorkReviewCriterionInput> criterionResults,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        var contextError = ValidateContext(item, execution, reviewer, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        return ReviewSuccessfulExecutionCore(item, execution, reviewer, criterionResults, hierarchy, context);
    }

    public static Result<(WorkItem, WorkReview, Event[])> ReviewSuccessfulExecution(
        this WorkItem item,
        WorkExecution execution,
        IEnumerable<WorkReviewCriterionInput> criterionResults,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        var contextError = ValidateCallerContext(item, execution, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        return ReviewSuccessfulExecutionCore(item, execution, null, criterionResults, hierarchy, context);
    }

    private static Result<(WorkItem, WorkReview, Event[])> ReviewSuccessfulExecutionCore(
        WorkItem item,
        WorkExecution execution,
        WorkActor? reviewer,
        IEnumerable<WorkReviewCriterionInput> criterionResults,
        WorkItemHierarchySnapshot hierarchy,
        MutationContext context)
    {
        if (hierarchy is null)
            return Error.Validation("An authoritative complete hierarchy is required.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        var hierarchyResult = hierarchy.ValidateCurrent(item);
        if (hierarchyResult.IsFailure)
            return hierarchyResult.Error.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (execution.Outcome != WorkExecutionOutcome.Succeeded)
            return Error.Validation("Successful execution review requires a succeeded execution.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (criterionResults is null)
            return Error.Validation("Criterion results are required.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();

        var supplied = criterionResults.ToArray();
        var criteria = item.VerificationCriteria;
        if (supplied.Any(result => result is null)
            || supplied.Length != criteria.Length
            || supplied.Select(result => result.CriterionId).Distinct().Count() != supplied.Length
            || supplied.Any(result => !criteria.Any(criterion => criterion.Id == result.CriterionId)))
            return Error.Validation("Every verification criterion must have exactly one result.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();

        var snapshots = criteria.Select(criterion =>
        {
            var result = supplied.Single(input => input.CriterionId == criterion.Id);
            return new WorkReviewCriterionResult(criterion.Id, criterion.Description,
                criterion.VerificationMethod, criterion.VerificationHint, result.Passed);
        }).ToArray();
        var verdict = snapshots.All(result => result.Passed == true)
            ? WorkReviewVerdict.Approved
            : WorkReviewVerdict.Rejected;
        var status = verdict == WorkReviewVerdict.Approved ? WorkItemStatus.Done : WorkItemStatus.Rejected;
        if (verdict == WorkReviewVerdict.Approved)
        {
            var completionResult = hierarchy.ValidateCompletion(item);
            if (completionResult.IsFailure)
                return completionResult.Error.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        }

        return Record(item, execution, reviewer, verdict, snapshots, null, null, null, null, status, context);
    }

    public static Result<(WorkItem, WorkReview, Event[])> ReviewFailedExecution(
        this WorkItem item,
        WorkExecution execution,
        WorkActor reviewer,
        WorkRecoveryDecision recoveryDecision,
        string cause,
        string recommendation,
        string? recoveryReason,
        MutationContext context)
    {
        var contextError = ValidateContext(item, execution, reviewer, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        return ReviewFailedExecutionCore(item, execution, reviewer, recoveryDecision, cause,
            recommendation, recoveryReason, context);
    }

    public static Result<(WorkItem, WorkReview, Event[])> ReviewFailedExecution(
        this WorkItem item,
        WorkExecution execution,
        WorkRecoveryDecision recoveryDecision,
        string cause,
        string recommendation,
        string? recoveryReason,
        MutationContext context)
    {
        var contextError = ValidateCallerContext(item, execution, context);
        if (contextError is not null)
            return contextError.ToFailureResult<(WorkItem, WorkReview, Event[])>();
        return ReviewFailedExecutionCore(item, execution, null, recoveryDecision, cause,
            recommendation, recoveryReason, context);
    }

    private static Result<(WorkItem, WorkReview, Event[])> ReviewFailedExecutionCore(
        WorkItem item,
        WorkExecution execution,
        WorkActor? reviewer,
        WorkRecoveryDecision recoveryDecision,
        string cause,
        string recommendation,
        string? recoveryReason,
        MutationContext context)
    {
        if (execution.Outcome is not (WorkExecutionOutcome.Failed or WorkExecutionOutcome.Abandoned))
            return Error.Validation("Failure review requires a failed or abandoned execution.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (!Enum.IsDefined(recoveryDecision))
            return Error.Validation("A valid recovery decision is required.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (recoveryDecision == WorkRecoveryDecision.Decompose)
            return Error.Validation("Decomposition review requires atomic recovery child and prerequisite creation.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (string.IsNullOrWhiteSpace(cause) || string.IsNullOrWhiteSpace(recommendation))
            return Error.Validation("A failure cause and recovery recommendation are required.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (recoveryDecision is WorkRecoveryDecision.Unresolved or WorkRecoveryDecision.Cancel
            && string.IsNullOrWhiteSpace(recoveryReason))
            return Error.Validation("A reason is required for unresolved and cancellation decisions.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();
        if (recoveryDecision is not (WorkRecoveryDecision.Retry or WorkRecoveryDecision.Unresolved
            or WorkRecoveryDecision.Cancel))
            return Error.Validation("The recovery decision is not supported.")
                .ToFailureResult<(WorkItem, WorkReview, Event[])>();

        var status = recoveryDecision switch
        {
            WorkRecoveryDecision.Retry => WorkItemStatus.Ready,
            WorkRecoveryDecision.Unresolved => WorkItemStatus.Blocked,
            WorkRecoveryDecision.Cancel => WorkItemStatus.Cancelled,
            _ => WorkItemStatus.Ready
        };
        var snapshots = item.VerificationCriteria.Select(criterion => new WorkReviewCriterionResult(
            criterion.Id, criterion.Description, criterion.VerificationMethod, criterion.VerificationHint, null))
            .ToArray();
        return Record(item, execution, reviewer, WorkReviewVerdict.Failed, snapshots, cause,
            recommendation, recoveryDecision, recoveryReason, status, context);
    }

    private static Result<(WorkItem, WorkReview, Event[])> Record(
        WorkItem item,
        WorkExecution execution,
        WorkActor? reviewer,
        WorkReviewVerdict verdict,
        WorkReviewCriterionResult[] criterionResults,
        string? cause,
        string? recommendation,
        WorkRecoveryDecision? recoveryDecision,
        string? recoveryReason,
        WorkItemStatus nextStatus,
        MutationContext context)
    {
        var reviewId = new WorkReviewId(GuidFactory.New());
        var reviewResult = context.Attribution is not null
            ? WorkReview.NewCaller(reviewId, item.Id, execution.Id, execution.LegacyExecutorId,
                context.Attribution, execution.Outcome!.Value, verdict, criterionResults, cause,
                recommendation, recoveryDecision, recoveryReason, 1, context.Now)
            : reviewer is not null && execution.LegacyExecutorId.HasValue
                ? WorkReview.New(reviewId, item.Id, execution.Id, execution.LegacyExecutorId.Value,
                    reviewer.Id, execution.LegacyExecutorId.Value == reviewer.Id, execution.Outcome!.Value,
                    verdict, criterionResults, cause, recommendation, recoveryDecision, recoveryReason, 1, context.Now)
                : Error.Validation("A review requires caller attribution or legacy reviewer identities.")
                    .ToFailureResult<WorkReview>();
        if (!reviewResult.IsSuccessGetValue(out var review))
            return reviewResult.Error.ToFailureResult<(WorkItem, WorkReview, Event[])>();

        var preparedResult = item.PrepareState(item.CurrentState with
        {
            Status = nextStatus,
            CurrentExecutionId = null,
            UpdatedAt = context.Now
        });
        if (!preparedResult.IsSuccessGetValue(out var preparedItem))
            return preparedResult.Error.ToFailureResult<(WorkItem, WorkReview, Event[])>();

        item.ApplyPreparedState(preparedItem);
        Event[] events =
        [
            new WorkReviewRecorded(review, context),
            new WorkItemReviewRecorded(item, review, context)
        ];
        return (item, review, events).ToResult();
    }

    internal static ValidationError? ValidateContext(
        WorkItem? item, WorkExecution? execution, WorkActor? reviewer, MutationContext? context)
    {
        var pendingError = ValidatePending(item, execution, context);
        if (pendingError is not null)
            return pendingError;
        if (reviewer is null || context!.LegacyActorId is not { } actorId || actorId.Value == Guid.Empty)
            return Error.Validation("A work item, execution, and reviewer are required.");
        if (!execution!.LegacyExecutorId.HasValue)
            return Error.Validation("Legacy review requires a stored executor identity.");
        if (reviewer.Id != actorId)
            return Error.Validation("The reviewer must match the mutation actor.");
        if (!reviewer.IsActive)
            return Error.Validation("An active reviewer is required.");
        return null;
    }

    internal static ValidationError? ValidateCallerContext(
        WorkItem? item, WorkExecution? execution, MutationContext? context)
    {
        var pendingError = ValidatePending(item, execution, context);
        if (pendingError is not null)
            return pendingError;
        if (context!.Attribution is not { Source: AttributionSource.Caller })
            return Error.Validation("Caller review requires caller attribution.");
        return null;
    }

    private static ValidationError? ValidatePending(
        WorkItem? item, WorkExecution? execution, MutationContext? context)
    {
        if (context is null)
            return Error.Validation("A mutation context is required.");
        if (context.Now == default)
            return Error.Validation("A non-default mutation time is required.");
        if (item is null || execution is null)
            return Error.Validation("A work item and execution are required.");
        if (context.Now < (item.UpdatedAt ?? item.CreatedAt)
            || !execution.CompletedAt.HasValue
            || context.Now < execution.CompletedAt.Value)
            return Error.Validation("The review time must not precede the latest item or execution change.");
        if (item.Status != WorkItemStatus.AwaitingReview
            || item.CurrentExecutionId != execution.Id
            || execution.WorkItemId != item.Id
            || item.AttemptCount != execution.AttemptNumber)
            return Error.Validation("The completed execution must match the item's pending review.");
        return null;
    }
}
