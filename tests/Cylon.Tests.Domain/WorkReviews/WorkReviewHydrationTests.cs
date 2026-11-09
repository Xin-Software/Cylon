using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkReviews;

public class WorkReviewHydrationTests
{
    private static readonly WorkReviewId ReviewId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    private static readonly WorkItemId ItemId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000002"));
    private static readonly WorkExecutionId ExecutionId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000003"));
    private static readonly WorkActorId ExecutorId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000004"));
    private static readonly WorkActorId ReviewerId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000005"));
    private static readonly DateTimeOffset ReviewedAt =
        new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly VerificationCriterionId CriterionId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000006"));

    [Theory]
    [InlineData(true, WorkReviewVerdict.Approved)]
    [InlineData(false, WorkReviewVerdict.Rejected)]
    public void New_RestoresSuccessfulReviewAndCopiesCriterionSnapshots(bool passed, WorkReviewVerdict verdict)
    {
        var results = new[] { Criterion(passed) };
        var review = New(outcome: WorkExecutionOutcome.Succeeded, verdict: verdict, results: results)
            .ToValueOrThrow();
        results[0] = Criterion(!passed);
        var exposed = review.CriterionResults;
        exposed[0] = Criterion(!passed);

        Assert.Equal(ReviewId, review.Id);
        Assert.Equal(ItemId, review.WorkItemId);
        Assert.Equal(ExecutionId, review.ExecutionId);
        Assert.Equal(ExecutorId, review.ExecutorId);
        Assert.Equal(ReviewerId, review.ReviewerId);
        Assert.False(review.IsSelfReview);
        Assert.Equal(verdict, review.Verdict);
        Assert.Equal(passed, review.CriterionResults[0].Passed);
        Assert.Equal("Criterion description", review.CriterionResults[0].Description);
        Assert.Equal(WorkExecutionOutcome.Succeeded, review.ExecutionOutcome);
        Assert.Equal(42, review.Version);
        Assert.Equal(ReviewedAt, review.ReviewedAt);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Retry, null)]
    [InlineData(WorkExecutionOutcome.Abandoned, WorkRecoveryDecision.Unresolved, "Need input")]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Cancel, "Stop work")]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Decompose, null)]
    public void New_RestoresFailureReviewDetails(
        WorkExecutionOutcome outcome, WorkRecoveryDecision recovery, string? reason)
    {
        var review = New(outcome: outcome, verdict: WorkReviewVerdict.Failed,
            results: [Criterion(null)], cause: "Cause", recommendation: "Recommendation",
            recoveryDecision: recovery, recoveryReason: reason).ToValueOrThrow();

        Assert.Equal(outcome, review.ExecutionOutcome);
        Assert.Equal(WorkReviewVerdict.Failed, review.Verdict);
        Assert.Equal("Cause", review.Cause);
        Assert.Equal("Recommendation", review.Recommendation);
        Assert.Equal(recovery, review.RecoveryDecision);
        Assert.Equal(reason, review.RecoveryReason);
        Assert.Null(review.CriterionResults[0].Passed);
    }

    [Theory]
    [InlineData(WorkReviewVerdict.Approved, false)]
    [InlineData(WorkReviewVerdict.Rejected, true)]
    public void New_RejectsInconsistentSuccessfulVerdict(WorkReviewVerdict verdict, bool passed)
    {
        AssertFailure(New(outcome: WorkExecutionOutcome.Succeeded, verdict: verdict, results: [Criterion(passed)]));
    }

    [Fact]
    public void New_RejectsInvalidIdentitiesSelfReviewAndNullCriterion()
    {
        AssertFailure(New(id: new WorkReviewId(Guid.Empty)));
        AssertFailure(New(itemId: new WorkItemId(Guid.Empty)));
        AssertFailure(New(executionId: new WorkExecutionId(Guid.Empty)));
        AssertFailure(New(executorId: new WorkActorId(Guid.Empty)));
        AssertFailure(New(reviewerId: new WorkActorId(Guid.Empty)));
        AssertFailure(New(selfReview: true, reviewerId: ReviewerId));
        AssertFailure(New(results: [null!]));
    }

    [Theory]
    [InlineData(WorkRecoveryDecision.Unresolved, null)]
    [InlineData(WorkRecoveryDecision.Cancel, "")]
    public void New_RejectsMissingFailureDetails(WorkRecoveryDecision recovery, string? reason)
    {
        AssertFailure(New(outcome: WorkExecutionOutcome.Failed, verdict: WorkReviewVerdict.Failed,
            results: [Criterion(null)], cause: "Cause", recommendation: "Recommendation",
            recoveryDecision: recovery, recoveryReason: reason));
        AssertFailure(New(outcome: WorkExecutionOutcome.Failed, verdict: WorkReviewVerdict.Failed,
            results: [Criterion(null)], cause: " ", recommendation: "Recommendation",
            recoveryDecision: WorkRecoveryDecision.Retry));
        AssertFailure(New(outcome: WorkExecutionOutcome.Failed, verdict: WorkReviewVerdict.Failed,
            results: [Criterion(null)], cause: "Cause", recommendation: " ",
            recoveryDecision: WorkRecoveryDecision.Retry));
    }

    private static WorkReviewCriterionResult Criterion(bool? passed) =>
        new(CriterionId, "Criterion description", VerificationMethod.Automated, "Check output", passed);

    private static Result<WorkReview> New(
        WorkReviewId? id = null,
        WorkItemId? itemId = null,
        WorkExecutionId? executionId = null,
        WorkActorId? executorId = null,
        WorkActorId? reviewerId = null,
        bool selfReview = false,
        WorkExecutionOutcome outcome = WorkExecutionOutcome.Succeeded,
        WorkReviewVerdict verdict = WorkReviewVerdict.Approved,
        WorkReviewCriterionResult[]? results = null,
        string? cause = null,
        string? recommendation = null,
        WorkRecoveryDecision? recoveryDecision = null,
        string? recoveryReason = null,
        int version = 42,
        DateTimeOffset? reviewedAt = null) =>
        WorkReview.New(id ?? ReviewId, itemId ?? ItemId, executionId ?? ExecutionId,
            executorId ?? ExecutorId, reviewerId ?? (selfReview ? ExecutorId : ReviewerId), selfReview,
            outcome, verdict, results ?? [Criterion(true)], cause, recommendation, recoveryDecision,
            recoveryReason, version, reviewedAt ?? ReviewedAt);

    private static void AssertFailure(Result<WorkReview> result)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value);
    }
}
