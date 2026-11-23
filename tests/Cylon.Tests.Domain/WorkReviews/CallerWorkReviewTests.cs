using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkReviews;

public class CallerWorkReviewTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly WorkItemId ItemId = new(Guid.Parse("00000000-0000-0000-0000-000000000101"));
    private static readonly WorkExecutionId ExecutionId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000102"));
    private static readonly VerificationCriterionId CriterionId =
        new(Guid.Parse("00000000-0000-0000-0000-000000000103"));

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void ReviewSuccessfulExecution_WithCallerClaim_DoesNotInferSelfReview(AttributionKind kind)
    {
        var (item, execution, hierarchy) = Pending(WorkExecutionOutcome.Succeeded);
        var attribution = Caller(kind, "same label");

        var (_, review, events) = item.ReviewSuccessfulExecution(
            execution, [new(CriterionId, true)], hierarchy, Context(attribution)).ToValueOrThrow();

        Assert.Equal(WorkItemStatus.Done, item.Status);
        Assert.Equal(attribution, review.ReviewAttribution);
        Assert.Null(review.LegacyExecutorId);
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal("Criterion snapshot", review.CriterionResults[0].Description);
        Assert.Equal(attribution, Assert.IsType<WorkReviewRecorded>(events[0]).Attribution);
        Assert.Null(Assert.IsType<WorkReviewRecorded>(events[0]).IsSelfReview);
    }

    [Fact]
    public void ReviewSuccessfulExecution_WithCallerClaim_PreservesLegacyExecutorWithoutReviewerIdentity()
    {
        var (item, _, hierarchy) = Pending(WorkExecutionOutcome.Succeeded);
        var executorId = new WorkActorId(Guid.Parse("00000000-0000-0000-0000-000000000105"));
        var execution = WorkExecution.New(ExecutionId, ItemId, executorId, WorkActorKind.Human,
            1, null, null, 1, StartedAt, StartedAt.AddMinutes(1),
            WorkExecutionOutcome.Succeeded, "Completed").ToValueOrThrow();
        var attribution = Caller(AttributionKind.Human, "same label");

        var review = item.ReviewSuccessfulExecution(
            execution, [new(CriterionId, true)], hierarchy, Context(attribution)).ToValueOrThrow().Item2;

        Assert.Equal(executorId, review.LegacyExecutorId);
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
    }

    [Theory]
    [InlineData(AttributionKind.Human, WorkRecoveryDecision.Retry, WorkItemStatus.Ready)]
    [InlineData(AttributionKind.Agent, WorkRecoveryDecision.Unresolved, WorkItemStatus.Blocked)]
    [InlineData(AttributionKind.Human, WorkRecoveryDecision.Cancel, WorkItemStatus.Cancelled)]
    public void ReviewFailedExecution_WithCallerClaim_PreservesRecoveryDecision(
        AttributionKind kind, WorkRecoveryDecision decision, WorkItemStatus status)
    {
        var (item, execution, _) = Pending(WorkExecutionOutcome.Failed);
        var attribution = Caller(kind, "same label");
        var reason = decision == WorkRecoveryDecision.Retry ? null : "Resolution reason";

        var (_, review, events) = item.ReviewFailedExecution(
            execution, decision, "Failure cause", "Recovery recommendation", reason, Context(attribution))
            .ToValueOrThrow();

        Assert.Equal(status, item.Status);
        Assert.Equal(attribution, review.ReviewAttribution);
        Assert.Null(review.LegacyExecutorId);
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal(decision, review.RecoveryDecision);
        Assert.All(review.CriterionResults, criterion => Assert.Null(criterion.Passed));
        Assert.Equal(attribution, Assert.IsType<WorkReviewRecorded>(events[0]).Attribution);
    }

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public void ReviewFailedExecutionAndDecompose_WithCallerClaim_RecordsRecoveryChildren(AttributionKind kind)
    {
        var (item, execution, hierarchy) = Pending(WorkExecutionOutcome.Abandoned);
        var attribution = Caller(kind, "same label");
        var childId = new WorkItemId(Guid.Parse("00000000-0000-0000-0000-000000000104"));
        WorkItemChildSpecification[] children =
        [
            new(childId, item.Id, "Repair", "Repair the cause", WorkItemKind.Implementation, [],
                [new() { Id = new(Guid.NewGuid()), Description = "The repair works",
                    VerificationMethod = VerificationMethod.Automated }], WorkItemDifficulty.Medium)
        ];

        var (_, review, created, events) = item.ReviewFailedExecutionAndDecompose(
            execution, "Failure cause", "Recovery recommendation", "The repair resolves the failure", true,
            children, hierarchy, Context(attribution)).ToValueOrThrow();

        Assert.Equal(WorkItemStatus.Ready, item.Status);
        Assert.Equal([childId], review.RecoveryChildIds);
        Assert.Equal(childId, created[0].Id);
        Assert.Equal([childId], item.Dependencies);
        Assert.Equal(attribution, review.ReviewAttribution);
        Assert.Null(review.LegacyExecutorId);
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal(attribution, Assert.IsType<WorkReviewRecorded>(events[0]).Attribution);
        Assert.Equal(WorkItemStatus.Backlog, created[0].Status);
    }

    [Fact]
    public void Review_WithCallerClaim_RejectsWrongPendingAttemptWithoutChanges()
    {
        var (item, execution, hierarchy) = Pending(WorkExecutionOutcome.Succeeded);
        var wrongExecution = WorkExecution.New(new WorkExecutionId(Guid.NewGuid()), item.Id,
            Caller(AttributionKind.Agent, "executor"), 2, "provider", "model", 1, StartedAt,
            StartedAt.AddMinutes(1), WorkExecutionOutcome.Succeeded, "Completed",
            Caller(AttributionKind.Human, "completer")).ToValueOrThrow();
        var context = Context(Caller(AttributionKind.Agent, "reviewer"));

        var result = item.ReviewSuccessfulExecution(
            wrongExecution, [new(CriterionId, true)], hierarchy, context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
    }

    [Fact]
    public void Review_WithCallerClaim_RejectsMismatchedAttemptNumberWithoutChanges()
    {
        var (item, execution, hierarchy) = Pending(WorkExecutionOutcome.Succeeded);
        var wrongAttempt = WorkExecution.New(execution.Id, item.Id,
            Caller(AttributionKind.Agent, "executor"), 2, "provider", "model", 1, StartedAt,
            StartedAt.AddMinutes(1), WorkExecutionOutcome.Succeeded, "Completed",
            Caller(AttributionKind.Human, "completer")).ToValueOrThrow();
        var context = Context(Caller(AttributionKind.Human, "reviewer"));

        var result = item.ReviewSuccessfulExecution(
            wrongAttempt, [new(CriterionId, true)], hierarchy, context);

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
    }

    [Fact]
    public void ReviewFailedExecutionAndDecompose_WithInvalidChild_LeavesPendingReviewUnchanged()
    {
        var (item, execution, hierarchy) = Pending(WorkExecutionOutcome.Failed);
        var invalidChild = new WorkItemChildSpecification(new(Guid.NewGuid()), item.Id,
            "", "Repair the cause", WorkItemKind.Implementation, [], [], WorkItemDifficulty.Low);

        var result = item.ReviewFailedExecutionAndDecompose(
            execution, "Failure cause", "Recovery recommendation", "Clear resolution", true,
            [invalidChild], hierarchy, Context(Caller(AttributionKind.Agent, "reviewer")));

        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
        Assert.Empty(item.Dependencies);
    }

    private static (WorkItem Item, WorkExecution Execution, WorkItemHierarchySnapshot Hierarchy) Pending(
        WorkExecutionOutcome outcome)
    {
        var item = WorkItem.New(ItemId, null, "Title", "Description", 1, WorkItemStatus.AwaitingReview,
            WorkItemKind.General, [], [new() { Id = CriterionId, Description = "Criterion snapshot",
                VerificationMethod = VerificationMethod.Automated, VerificationHint = "Run the check" }],
            StartedAt, StartedAt, ExecutionId, 1).ToValueOrThrow();
        var execution = WorkExecution.New(ExecutionId, ItemId, Caller(AttributionKind.Agent, "same label"),
            1, "provider", "model", 1, StartedAt, StartedAt.AddMinutes(1), outcome, "Completed",
            Caller(AttributionKind.Human, "same label")).ToValueOrThrow();
        var hierarchy = WorkItemHierarchySnapshot.Create([item], [item.Id]).ToValueOrThrow();
        return (item, execution, hierarchy);
    }

    private static CallerAttribution Caller(AttributionKind kind, string label) =>
        CallerAttribution.CreateCaller(kind, label).ToValueOrThrow();

    private static MutationContext Context(CallerAttribution attribution) =>
        MutationContext.ForCaller(attribution, StartedAt.AddMinutes(2));
}
