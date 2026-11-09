using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using System.Text.Json;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkReviews;

public class WorkReviewOperationsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly WorkActorId ExecutorId = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    private static readonly WorkActorId ReviewerId = new(Guid.Parse("00000000-0000-0000-0000-000000000002"));
    private static readonly WorkItemId ItemId = new(Guid.Parse("00000000-0000-0000-0000-000000000003"));
    private static readonly VerificationCriterionId CriterionOneId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000004"));
    private static readonly VerificationCriterionId CriterionTwoId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000005"));
    private static readonly MutationContext ExecutionContext = new(ExecutorId, Now);
    private static readonly MutationContext ReviewContext = new(ReviewerId, Now.AddMinutes(2));

    [Fact]
    public void ReviewSuccessfulExecution_AllCriteriaPass_ApprovesAndCompletesItem()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: false);

        var (returnedItem, review, events) = item.ReviewSuccessfulExecution(
            execution, reviewer, [new(CriterionOneId, true), new(CriterionTwoId, true)], ReviewContext)
            .ToValueOrThrow();

        Assert.Same(item, returnedItem);
        Assert.Equal(WorkItemStatus.Done, item.Status);
        Assert.Null(item.CurrentExecutionId);
        Assert.Equal(2, item.Version);
        Assert.Equal(1, review.Version);
        Assert.Equal(item.Id, review.WorkItemId);
        Assert.Equal(execution.Id, review.ExecutionId);
        Assert.Equal(execution.ExecutorId, review.ExecutorId);
        Assert.Equal(reviewer.Id, review.ReviewerId);
        Assert.False(review.IsSelfReview);
        Assert.Equal(WorkExecutionOutcome.Succeeded, review.ExecutionOutcome);
        Assert.Equal(WorkReviewVerdict.Approved, review.Verdict);
        Assert.Equal([CriterionOneId, CriterionTwoId], review.CriterionResults.Select(result => result.CriterionId));
        Assert.Equal("First criterion", review.CriterionResults[0].Description);
        Assert.Equal(VerificationMethod.Automated, review.CriterionResults[0].VerificationMethod);
        Assert.Equal("Run the tests", review.CriterionResults[0].VerificationHint);
        Assert.All(review.CriterionResults, result => Assert.True(result.Passed));
        Assert.Equal(2, events.Length);
        var reviewEvent = Assert.IsType<WorkReviewRecorded>(events[0]);
        AssertAudit(reviewEvent, review.Id.Value, nameof(WorkReview), review.Version, ReviewContext);
        Assert.Equal(review.CriterionResults, reviewEvent.CriterionResults);
        var itemEvent = Assert.IsType<WorkItemReviewRecorded>(events[1]);
        AssertAudit(itemEvent, item.Id.Value, nameof(WorkItem), item.Version, ReviewContext);
        Assert.Equal(WorkItemStatus.AwaitingReview, itemEvent.OldStatus);
        Assert.Equal(WorkItemStatus.Done, itemEvent.NewStatus);
        Assert.Equal(review.Id, itemEvent.ReviewId);
    }

    [Fact]
    public void ReviewSuccessfulExecution_FailedCriterion_RejectsWithoutCompletingItem()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: false);

        var review = item.ReviewSuccessfulExecution(
            execution, reviewer, [new(CriterionOneId, true), new(CriterionTwoId, false)], ReviewContext)
            .ToValueOrThrow().Item2;

        Assert.Equal(WorkItemStatus.Rejected, item.Status);
        Assert.Null(item.CurrentExecutionId);
        Assert.Equal(WorkReviewVerdict.Rejected, review.Verdict);
        Assert.False(review.CriterionResults[1].Passed);
        Assert.Null(review.RecoveryDecision);
        item.SetVerificationCriteria(
            [new() { Id = CriterionTwoId, Description = "Changed after review" }],
            ReviewContext with { Now = ReviewContext.Now.AddMinutes(1) }).ToValueOrThrow();
        Assert.Equal("Second criterion", review.CriterionResults[1].Description);
        Assert.True(item.StartExecution(reviewer, [], null, null,
            ReviewContext with { Now = ReviewContext.Now.AddMinutes(2) }).IsSuccess);
    }

    [Fact]
    public void ReviewSuccessfulExecution_AllowsAndAuditsSelfReview()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: true);

        var context = ReviewContext with { ActorId = reviewer.Id };
        var (_, review, events) = item.ReviewSuccessfulExecution(
            execution, reviewer, [new(CriterionOneId, true), new(CriterionTwoId, true)], context)
            .ToValueOrThrow();

        Assert.True(review.IsSelfReview);
        Assert.Equal(execution.ExecutorId, review.ReviewerId);
        Assert.True(Assert.IsType<WorkReviewRecorded>(events[0]).IsSelfReview);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Retry, WorkItemStatus.Ready, null)]
    [InlineData(WorkExecutionOutcome.Abandoned, WorkRecoveryDecision.Unresolved, WorkItemStatus.Blocked, "Need input")]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Cancel, WorkItemStatus.Cancelled, "Stop work")]
    public void ReviewFailedExecution_RecordsCauseAndRecovery(
        WorkExecutionOutcome outcome, WorkRecoveryDecision recovery, WorkItemStatus status, string? reason)
    {
        var (item, execution, reviewer) = CompletedExecution(outcome, hasCriteria: true, selfReview: false);

        var (returnedItem, review, events) = item.ReviewFailedExecution(
            execution, reviewer, recovery, "The attempt failed", "Add diagnostic coverage", reason, ReviewContext)
            .ToValueOrThrow();

        Assert.Same(item, returnedItem);
        Assert.Equal(status, item.Status);
        Assert.Null(item.CurrentExecutionId);
        Assert.Equal(WorkReviewVerdict.Failed, review.Verdict);
        Assert.Equal(outcome, review.ExecutionOutcome);
        Assert.Equal("The attempt failed", review.Cause);
        Assert.Equal("Add diagnostic coverage", review.Recommendation);
        Assert.Equal(recovery, review.RecoveryDecision);
        Assert.Equal(reason, review.RecoveryReason);
        Assert.Equal(2, review.CriterionResults.Length);
        Assert.All(review.CriterionResults, result => Assert.Null(result.Passed));
        Assert.Equal(2, events.Length);
        Assert.Equal(status, Assert.IsType<WorkItemReviewRecorded>(events[1]).NewStatus);
        Assert.NotEqual(WorkItemStatus.Done, item.Status);
    }

    [Fact]
    public void ReviewFailedExecution_DecomposeIsRejectedUntilAtomicChildCreationExists()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Failed, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);

        AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Decompose,
            "The attempt failed", "Create recovery work", null, ReviewContext), item, execution, before);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Succeeded)]
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    public void ReviewOperations_RejectMismatchedOutcomeWithoutChanges(WorkExecutionOutcome storedOutcome)
    {
        var (item, execution, reviewer) = CompletedExecution(storedOutcome, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);

        if (storedOutcome == WorkExecutionOutcome.Succeeded)
            AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Retry,
                "Cause", "Recommendation", null, ReviewContext), item, execution, before);
        else
            AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer, [], ReviewContext),
                item, execution, before);
    }

    [Fact]
    public void ReviewSuccessfulExecution_RequiresExactUniqueCriterionResults()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);

        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer, [], ReviewContext),
            item, execution, before);
        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer, [new(CriterionOneId, true)],
            ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer,
            [new(CriterionOneId, true), new(CriterionOneId, false)], ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer,
            [new(CriterionOneId, true), new(new VerificationCriterionId(Guid.NewGuid()), true)], ReviewContext),
            item, execution, before);
    }

    [Fact]
    public void ReviewFailure_RequiresCauseRecommendationAndRecoveryReasonWhenApplicable()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Failed, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);

        AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Retry,
            " ", "Recommendation", null, ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Retry,
            "Cause", " ", null, ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Unresolved,
            "Cause", "Recommendation", null, ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewFailedExecution(execution, reviewer, WorkRecoveryDecision.Cancel,
            "Cause", "Recommendation", " ", ReviewContext), item, execution, before);
    }

    [Fact]
    public void ReviewOperations_RequireActiveReviewerAndMatchingContext()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);
        var inactiveReviewer = WorkActor.New(reviewer.Id, reviewer.Kind, reviewer.DisplayName,
            reviewer.ProfileId, reviewer.Version + 1, false).ToValueOrThrow();

        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, inactiveReviewer,
            [new(CriterionOneId, true), new(CriterionTwoId, true)], ReviewContext), item, execution, before);
        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer,
            [new(CriterionOneId, true), new(CriterionTwoId, true)],
            ReviewContext with { ActorId = ExecutorId }), item, execution, before);
    }

    [Fact]
    public void ReviewOperations_RequireMatchingPendingAttemptAndAllowOnlyOneReview()
    {
        var (item, execution, reviewer) = CompletedExecution(
            WorkExecutionOutcome.Succeeded, hasCriteria: true, selfReview: false);
        var before = Snapshot(item, execution);
        var otherExecution = WorkExecution.New(new WorkExecutionId(Guid.NewGuid()), item.Id, execution.ExecutorId,
            execution.ExecutorKind, execution.AttemptNumber, null, null, execution.Version, execution.StartedAt,
            execution.CompletedAt, execution.Outcome, execution.Summary).ToValueOrThrow();

        AssertReviewFailed(item.ReviewSuccessfulExecution(otherExecution, reviewer,
            [new(CriterionOneId, true), new(CriterionTwoId, true)], ReviewContext), item, execution, before);

        item.ReviewSuccessfulExecution(execution, reviewer,
            [new(CriterionOneId, true), new(CriterionTwoId, true)], ReviewContext).ToValueOrThrow();
        var reviewedSnapshot = Snapshot(item, execution);
        AssertReviewFailed(item.ReviewSuccessfulExecution(execution, reviewer,
            [new(CriterionOneId, true), new(CriterionTwoId, true)],
            ReviewContext with { Now = ReviewContext.Now.AddMinutes(1) }), item, execution, reviewedSnapshot);
    }

    [Fact]
    public void CriteriaCannotChangeDuringExecutionOrPendingReview()
    {
        var actor = Actor(ExecutorId);
        var item = Item(hasCriteria: true);
        var (_, execution, _) = item.StartExecution(actor, [], null, null, ExecutionContext)
            .ToValueOrThrow();
        var started = JsonSerializer.Serialize(item);

        Assert.True(item.SetVerificationCriteria([], ReviewContext).IsFailure);
        Assert.Equal(started, JsonSerializer.Serialize(item));

        item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded, "Completed",
            ExecutionContext with { Now = Now.AddMinutes(1) }).ToValueOrThrow();
        var pending = JsonSerializer.Serialize(item);

        Assert.True(item.SetVerificationCriteria([], ReviewContext).IsFailure);
        Assert.Equal(pending, JsonSerializer.Serialize(item));
    }

    private static (WorkItem Item, WorkExecution Execution, WorkActor Reviewer) CompletedExecution(
        WorkExecutionOutcome outcome, bool hasCriteria, bool selfReview)
    {
        var reviewerId = selfReview ? ExecutorId : ReviewerId;
        var executor = Actor(ExecutorId);
        var reviewer = Actor(reviewerId);
        var item = Item(hasCriteria);
        var (startedItem, execution, _) = item.StartExecution(executor, [], null, null, ExecutionContext)
            .ToValueOrThrow();
        startedItem.CompleteExecution(execution, executor, outcome, "Attempt summary",
            ExecutionContext with { Now = Now.AddMinutes(1) }).ToValueOrThrow();
        return (startedItem, execution, reviewer);
    }

    private static WorkItem Item(bool hasCriteria) =>
        WorkItem.New(ItemId, null, "Title", "Description", 1, WorkItemStatus.Ready, WorkItemKind.General,
            [], hasCriteria ? Criteria() : [], Now.AddDays(-1), null, null, 0).ToValueOrThrow();

    private static VerificationCriterion[] Criteria() =>
    [
        new()
        {
            Id = CriterionOneId,
            Description = "First criterion",
            VerificationMethod = VerificationMethod.Automated,
            VerificationHint = "Run the tests"
        },
        new()
        {
            Id = CriterionTwoId,
            Description = "Second criterion",
            VerificationMethod = VerificationMethod.Manual,
            VerificationHint = "Check the result"
        }
    ];

    private static WorkActor Actor(WorkActorId id) =>
        WorkActor.New(id, WorkActorKind.Human, "Reviewer", null, 1, true).ToValueOrThrow();

    private static string Snapshot(WorkItem item, WorkExecution execution) =>
        JsonSerializer.Serialize(new { Item = item, Execution = execution });

    private static void AssertReviewFailed(
        Result<(WorkItem, WorkReview, Event[])> result,
        WorkItem item,
        WorkExecution execution,
        string before)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Equal(before, Snapshot(item, execution));
    }

    private static void AssertAudit(
        WorkDomainEvent domainEvent, Guid aggregateId, string aggregateType, int version, MutationContext context)
    {
        Assert.Equal(aggregateId, domainEvent.AggregateId);
        Assert.Equal(aggregateType, domainEvent.AggregateType);
        Assert.Equal(context.ActorId, domainEvent.ActorId);
        Assert.Equal(version, domainEvent.Version);
        Assert.Equal(context.Now, domainEvent.OccurredAtUtc);
    }
}
