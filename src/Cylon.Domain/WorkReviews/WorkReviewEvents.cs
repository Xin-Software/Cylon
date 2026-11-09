using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;

namespace Cylon.Domain.WorkReviews;

public sealed record WorkReviewRecorded : WorkDomainEvent
{
    private readonly WorkReviewCriterionResult[] _criterionResults;
    private readonly WorkItemId[] _recoveryChildIds;

    public WorkReviewRecorded(WorkReview review, MutationContext context)
        : base(review.Id.Value, nameof(WorkReview), context.ActorId, review.Version, context.Now)
    {
        WorkItemId = review.WorkItemId;
        ExecutionId = review.ExecutionId;
        ExecutorId = review.ExecutorId;
        ReviewerId = review.ReviewerId;
        IsSelfReview = review.IsSelfReview;
        ExecutionOutcome = review.ExecutionOutcome;
        Verdict = review.Verdict;
        _criterionResults = review.CriterionResults;
        Cause = review.Cause;
        Recommendation = review.Recommendation;
        RecoveryDecision = review.RecoveryDecision;
        RecoveryReason = review.RecoveryReason;
        _recoveryChildIds = review.RecoveryChildIds;
        ReviewedAt = review.ReviewedAt;
    }

    public WorkItemId WorkItemId { get; }
    public WorkExecutionId ExecutionId { get; }
    public WorkActorId ExecutorId { get; }
    public WorkActorId ReviewerId { get; }
    public bool IsSelfReview { get; }
    public WorkExecutionOutcome ExecutionOutcome { get; }
    public WorkReviewVerdict Verdict { get; }
    public WorkReviewCriterionResult[] CriterionResults => _criterionResults.ToArray();
    public string? Cause { get; }
    public string? Recommendation { get; }
    public WorkRecoveryDecision? RecoveryDecision { get; }
    public string? RecoveryReason { get; }
    public WorkItemId[] RecoveryChildIds => _recoveryChildIds.ToArray();
    public DateTimeOffset ReviewedAt { get; }
}

public sealed record WorkItemReviewRecorded : WorkDomainEvent
{
    public WorkItemReviewRecorded(WorkItem item, WorkReview review, MutationContext context)
        : base(item.Id.Value, nameof(WorkItem), context.ActorId, item.Version, context.Now)
    {
        ReviewId = review.Id;
        ExecutionId = review.ExecutionId;
        ReviewerId = review.ReviewerId;
        Verdict = review.Verdict;
        RecoveryDecision = review.RecoveryDecision;
        OldStatus = WorkItemStatus.AwaitingReview;
        NewStatus = item.Status;
    }

    public WorkReviewId ReviewId { get; }
    public WorkExecutionId ExecutionId { get; }
    public WorkActorId ReviewerId { get; }
    public WorkReviewVerdict Verdict { get; }
    public WorkRecoveryDecision? RecoveryDecision { get; }
    public WorkItemStatus OldStatus { get; }
    public WorkItemStatus NewStatus { get; }
}
