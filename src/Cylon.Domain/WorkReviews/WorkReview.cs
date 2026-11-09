using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using FluentValidation;

namespace Cylon.Domain.WorkReviews;

public sealed class WorkReview
{
    private readonly WorkReviewCriterionResult[] _criterionResults;

    public WorkReviewId Id { get; }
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
    public int Version { get; }
    public DateTimeOffset ReviewedAt { get; }

    private WorkReview(
        WorkReviewId id,
        WorkItemId workItemId,
        WorkExecutionId executionId,
        WorkActorId executorId,
        WorkActorId reviewerId,
        bool isSelfReview,
        WorkExecutionOutcome executionOutcome,
        WorkReviewVerdict verdict,
        WorkReviewCriterionResult[] criterionResults,
        string? cause,
        string? recommendation,
        WorkRecoveryDecision? recoveryDecision,
        string? recoveryReason,
        int version,
        DateTimeOffset reviewedAt)
    {
        Id = id;
        WorkItemId = workItemId;
        ExecutionId = executionId;
        ExecutorId = executorId;
        ReviewerId = reviewerId;
        IsSelfReview = isSelfReview;
        ExecutionOutcome = executionOutcome;
        Verdict = verdict;
        _criterionResults = criterionResults.ToArray();
        Cause = cause;
        Recommendation = recommendation;
        RecoveryDecision = recoveryDecision;
        RecoveryReason = recoveryReason;
        Version = version;
        ReviewedAt = reviewedAt;
    }

    public static Result<WorkReview> New(
        WorkReviewId id,
        WorkItemId workItemId,
        WorkExecutionId executionId,
        WorkActorId executorId,
        WorkActorId reviewerId,
        bool isSelfReview,
        WorkExecutionOutcome executionOutcome,
        WorkReviewVerdict verdict,
        WorkReviewCriterionResult[] criterionResults,
        string? cause,
        string? recommendation,
        WorkRecoveryDecision? recoveryDecision,
        string? recoveryReason,
        int version,
        DateTimeOffset reviewedAt)
    {
        if (criterionResults is null)
            return Error.Validation("Review criterion results are required.")
                .ToFailureResult<WorkReview>();

        var review = new WorkReview(id, workItemId, executionId, executorId, reviewerId, isSelfReview,
            executionOutcome, verdict, criterionResults, cause, recommendation, recoveryDecision,
            recoveryReason, version, reviewedAt);
        var validation = Validator.Validate(review).ToResult();
        if (validation.IsFailure)
            return validation.Error.ToFailureResult<WorkReview>();

        return review.ToResult();
    }

    private sealed class ReviewValidator : AbstractValidator<WorkReview>
    {
        public ReviewValidator()
        {
            RuleFor(review => review.Id.Value).NotEmpty();
            RuleFor(review => review.WorkItemId.Value).NotEmpty();
            RuleFor(review => review.ExecutionId.Value).NotEmpty();
            RuleFor(review => review.ExecutorId.Value).NotEmpty();
            RuleFor(review => review.ReviewerId.Value).NotEmpty();
            RuleFor(review => review.IsSelfReview)
                .Must((review, isSelfReview) => isSelfReview == (review.ExecutorId == review.ReviewerId))
                .WithMessage("The self-review flag must match the executor and reviewer identities.");
            RuleFor(review => review.ExecutionOutcome).IsInEnum();
            RuleFor(review => review.Verdict).IsInEnum();
            RuleFor(review => review.Version).GreaterThan(0);
            RuleFor(review => review.ReviewedAt).NotEmpty();
            RuleFor(review => review._criterionResults).NotNull();
            RuleFor(review => review._criterionResults)
                .Must(results => results.All(result => result is not null && result.CriterionId.Value != Guid.Empty))
                .WithMessage("Review criteria must have nonempty IDs.");
            RuleFor(review => review._criterionResults)
                .Must(results => results.All(result => result is not null)
                    && results.Select(result => result.CriterionId).Distinct().Count() == results.Length)
                .WithMessage("Review criterion IDs must be unique.");
            RuleFor(review => review).Must(HasValidOutcomeDetails)
                .WithMessage("Review details must match the execution outcome and verdict.");
        }

        private static bool HasValidOutcomeDetails(WorkReview review)
        {
            if (review._criterionResults.Any(result => result is null))
                return false;

            if (review.ExecutionOutcome == WorkExecutionOutcome.Succeeded)
            {
                if (review.Cause is not null || review.Recommendation is not null
                    || review.RecoveryDecision.HasValue || review.RecoveryReason is not null
                    || review._criterionResults.Any(result => !result.Passed.HasValue))
                    return false;

                return review.Verdict switch
                {
                    WorkReviewVerdict.Approved => review._criterionResults.All(result => result.Passed.GetValueOrDefault()),
                    WorkReviewVerdict.Rejected => review._criterionResults.Any(result => !result.Passed.GetValueOrDefault()),
                    _ => false
                };
            }

            if (review.ExecutionOutcome is not (WorkExecutionOutcome.Failed or WorkExecutionOutcome.Abandoned)
                || review.Verdict != WorkReviewVerdict.Failed
                || review._criterionResults.Any(result => result.Passed.HasValue)
                || string.IsNullOrWhiteSpace(review.Cause)
                || string.IsNullOrWhiteSpace(review.Recommendation)
                || !review.RecoveryDecision.HasValue
                || !Enum.IsDefined(review.RecoveryDecision.Value))
                return false;

            return review.RecoveryDecision.Value switch
            {
                WorkRecoveryDecision.Unresolved or WorkRecoveryDecision.Cancel =>
                    !string.IsNullOrWhiteSpace(review.RecoveryReason),
                WorkRecoveryDecision.Retry or WorkRecoveryDecision.Decompose => true,
                _ => false
            };
        }
    }

    private static readonly ReviewValidator Validator = new();
}

public readonly record struct WorkReviewId(Guid Value);

public enum WorkReviewVerdict
{
    Approved = 10,
    Rejected = 20,
    Failed = 30
}

public enum WorkRecoveryDecision
{
    Retry = 10,
    Decompose = 20,
    Unresolved = 30,
    Cancel = 40
}

public sealed record WorkReviewCriterionInput(VerificationCriterionId CriterionId, bool Passed);

public sealed record WorkReviewCriterionResult(
    VerificationCriterionId CriterionId,
    string Description,
    VerificationMethod VerificationMethod,
    string? VerificationHint,
    bool? Passed);
