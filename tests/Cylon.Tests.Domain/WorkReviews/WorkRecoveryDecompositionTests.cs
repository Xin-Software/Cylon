using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using System.Text.Json;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkReviews;

public class WorkRecoveryDecompositionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
    private static readonly WorkActorId ActorId = new(Guid.NewGuid());
    private static readonly MutationContext Context = new(ActorId, Now.AddMinutes(2));

    [Theory]
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    public void Recovery_RecordsExactChildrenAndBlocksRetryUntilEveryPrerequisiteIsDone(
        WorkExecutionOutcome outcome)
    {
        var prerequisite = Item(status: WorkItemStatus.Done);
        var (parent, execution, reviewer) = Pending(outcome, [prerequisite.Id]);
        var executionBefore = JsonSerializer.Serialize(execution);
        var oldDependencies = parent.Dependencies;
        var specifications = new[] { Child(parent), Child(parent) };
        specifications[1] = specifications[1] with { Dependencies = [specifications[0].Id] };

        var (returned, review, children, events) = Recover(parent, execution, reviewer, specifications,
            Hierarchy(parent, prerequisite)).ToValueOrThrow();

        Assert.Same(parent, returned);
        Assert.Equal(WorkItemStatus.Ready, parent.Status);
        Assert.Null(parent.CurrentExecutionId);
        Assert.Equal(2, parent.Version);
        Assert.Equal(1, parent.AttemptCount);
        Assert.Equal(Context.Now, parent.UpdatedAt);
        Assert.Equal("Parent", parent.Title);
        Assert.Equal("Description", parent.Description);
        Assert.Equal(executionBefore, JsonSerializer.Serialize(execution));
        Assert.Equal(specifications.Select(child => child.Id), review.RecoveryChildIds);
        Assert.Equal(children.Select(child => child.Id), review.RecoveryChildIds);
        Assert.Equal(oldDependencies.Concat(review.RecoveryChildIds), parent.Dependencies);
        Assert.Equal(WorkRecoveryDecision.Decompose, review.RecoveryDecision);
        Assert.Equal(WorkReviewVerdict.Failed, review.Verdict);
        Assert.Equal("Failure cause", review.Cause);
        Assert.Equal("Implement these repairs", review.Recommendation);
        Assert.Equal("The specified repairs resolve the failure", review.RecoveryReason);
        Assert.Equal(execution.Id, review.ExecutionId);
        Assert.True(review.IsSelfReview);
        Assert.All(review.CriterionResults, criterion => Assert.Null(criterion.Passed));
        Assert.All(children, child =>
        {
            Assert.Equal(parent.Id, child.ParentId);
            Assert.Equal(WorkItemStatus.Backlog, child.Status);
            Assert.Equal(1, child.Version);
            Assert.Equal(Context.Now, child.CreatedAt);
            Assert.Null(child.CurrentExecutionId);
            Assert.Equal(0, child.AttemptCount);
        });
        Assert.Equal(specifications[1].Dependencies, children[1].Dependencies);
        Assert.Equal(6, events.Length);
        var reviewEvent = Assert.IsType<WorkReviewRecorded>(events[0]);
        Assert.Equal(review.RecoveryChildIds, reviewEvent.RecoveryChildIds);
        Assert.IsType<WorkItemReviewRecorded>(events[1]);
        Assert.Equal(review.RecoveryChildIds,
            Assert.IsType<WorkItemDecomposed>(events[2]).Children.Select(child => new WorkItemId(child.AggregateId)));
        Assert.All(events.Skip(3).Take(2), domainEvent => Assert.IsType<WorkItemCreated>(domainEvent));
        var dependencyEvent = Assert.IsType<WorkItemDependenciesChanged>(events[5]);
        Assert.Equal(oldDependencies, dependencyEvent.OldDependencies);
        Assert.Equal(parent.Dependencies, dependencyEvent.NewDependencies);
        Assert.All(events.Cast<WorkDomainEvent>(), domainEvent =>
        {
            Assert.Equal(Context.ActorId, domainEvent.ActorId);
            Assert.Equal(Context.Now, domainEvent.OccurredAtUtc);
            Assert.Equal(domainEvent.AggregateId == parent.Id.Value ? parent.Version : 1, domainEvent.Version);
        });

        var after = Snapshot(parent, execution);
        Assert.True(parent.StartExecution(reviewer, [prerequisite, .. children], null, null, Context).IsFailure);
        Assert.Equal(after, Snapshot(parent, execution));
        var doneChildren = children.Select(child => Copy(child, WorkItemStatus.Done)).ToArray();
        Assert.True(parent.StartExecution(reviewer, [prerequisite, doneChildren[0], children[1]],
            null, null, Context).IsFailure);
        Assert.True(parent.StartExecution(reviewer, [prerequisite, doneChildren[0],
            Copy(children[1], WorkItemStatus.Cancelled)], null, null, Context).IsFailure);
        Assert.True(parent.StartExecution(reviewer, [prerequisite, .. doneChildren], null, null, Context).IsSuccess);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("null-child")]
    [InlineData("unclear")]
    [InlineData("cause")]
    [InlineData("recommendation")]
    [InlineData("reason")]
    [InlineData("last-invalid")]
    [InlineData("empty-child-id")]
    [InlineData("invalid-kind")]
    [InlineData("invalid-description")]
    [InlineData("null-dependencies")]
    [InlineData("null-criteria")]
    [InlineData("invalid-criterion")]
    [InlineData("duplicate")]
    [InlineData("existing-id")]
    [InlineData("wrong-parent")]
    [InlineData("nested")]
    [InlineData("missing-dependency")]
    [InlineData("dependency-cycle")]
    [InlineData("parent-dependency")]
    [InlineData("cross-branch-deadlock")]
    [InlineData("null-hierarchy")]
    [InlineData("stale-hierarchy")]
    public void Recovery_InvalidPlanLeavesEveryAggregateUntouchedAndReturnsNoEvents(string invalid)
    {
        var (parent, execution, reviewer) = Pending(WorkExecutionOutcome.Failed);
        var other = Item(dependencies: [parent.Id]);
        var hierarchy = Hierarchy(parent, other);
        WorkItemChildSpecification[] children = [Child(parent), Child(parent)];
        var cause = "Failure cause";
        var recommendation = "Implement these repairs";
        var reason = "The specified repairs resolve the failure";
        switch (invalid)
        {
            case "empty": children = []; break;
            case "null": children = null!; break;
            case "null-child": children[1] = null!; break;
            case "cause": cause = " "; break;
            case "recommendation": recommendation = ""; break;
            case "reason": reason = " "; break;
            case "last-invalid": children[1] = children[1] with { Title = "" }; break;
            case "empty-child-id": children[1] = children[1] with { Id = default }; break;
            case "invalid-kind": children[1] = children[1] with { Kind = (WorkItemKind)0 }; break;
            case "invalid-description": children[1] = children[1] with { Description = "" }; break;
            case "null-dependencies": children[1] = children[1] with { Dependencies = null! }; break;
            case "null-criteria": children[1] = children[1] with { VerificationCriteria = null! }; break;
            case "invalid-criterion":
                children[1] = children[1] with { VerificationCriteria = [new() {
                    Id = new(Guid.NewGuid()), Description = "", VerificationMethod = VerificationMethod.Manual }] };
                break;
            case "duplicate": children[1] = children[0]; break;
            case "existing-id": children[1] = children[1] with { Id = other.Id }; break;
            case "wrong-parent": children[1] = children[1] with { ParentId = other.Id }; break;
            case "nested": children[1] = children[1] with { ParentId = children[0].Id }; break;
            case "missing-dependency":
                children[1] = children[1] with { Dependencies = [new(Guid.NewGuid())] }; break;
            case "dependency-cycle":
                children[0] = children[0] with { Dependencies = [children[1].Id] };
                children[1] = children[1] with { Dependencies = [children[0].Id] }; break;
            case "parent-dependency":
                children[1] = children[1] with { Dependencies = [parent.Id] }; break;
            case "cross-branch-deadlock":
                children[1] = children[1] with { Dependencies = [other.Id] }; break;
            case "null-hierarchy": hierarchy = null!; break;
            case "stale-hierarchy": hierarchy = Hierarchy(Item()); break;
        }
        var before = Snapshot(parent, execution);
        var otherBefore = JsonSerializer.Serialize(other);

        var result = parent.ReviewFailedExecutionAndDecompose(execution, reviewer, cause, recommendation,
            reason, invalid != "unclear", children, hierarchy, Context);

        AssertFailure(result, parent, execution, before);
        Assert.Equal(otherBefore, JsonSerializer.Serialize(other));
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("actor-mismatch")]
    [InlineData("execution-mismatch")]
    [InlineData("succeeded")]
    [InlineData("uncompleted")]
    [InlineData("early-time")]
    [InlineData("null-context")]
    [InlineData("version-overflow")]
    public void Recovery_RejectsInvalidReviewContextWithoutChanges(string invalid)
    {
        var (parent, execution, reviewer) = Pending(
            invalid == "succeeded" ? WorkExecutionOutcome.Succeeded : WorkExecutionOutcome.Abandoned);
        var context = Context;
        switch (invalid)
        {
            case "inactive":
                reviewer = WorkActor.New(ActorId, WorkActorKind.Human, "Reviewer", null, 1, false).ToValueOrThrow();
                break;
            case "actor-mismatch": context = context with { ActorId = new(Guid.NewGuid()) }; break;
            case "execution-mismatch": execution = Pending(WorkExecutionOutcome.Failed).Execution; break;
            case "uncompleted":
                parent = Item();
                execution = parent.StartExecution(reviewer, [], null, null, context).ToValueOrThrow().Item2;
                break;
            case "early-time": context = context with { Now = Now }; break;
            case "null-context": context = null!; break;
            case "version-overflow": parent = Copy(parent, parent.Status, int.MaxValue); break;
        }
        var before = Snapshot(parent, execution);
        var result = parent.ReviewFailedExecutionAndDecompose(execution, reviewer, "Failure cause",
            "Implement these repairs", "The specified repairs resolve the failure", true,
            [Child(parent)], Hierarchy(parent), context);
        AssertFailure(result, parent, execution, before);
    }

    [Fact]
    public void Recovery_RejectsDuplicateReviewAndKeepsPublicPendingReviewGuards()
    {
        var (parent, execution, reviewer) = Pending(WorkExecutionOutcome.Failed);
        var children = new[] { Child(parent) };
        var hierarchy = Hierarchy(parent);
        var before = Snapshot(parent, execution);
        Assert.True(parent.Decompose(children, hierarchy, Context).IsFailure);
        Assert.True(parent.SetTitle("Changed", Context).IsFailure);
        Assert.Equal(before, Snapshot(parent, execution));
        var (_, _, created, _) = Recover(parent, execution, reviewer, children, hierarchy).ToValueOrThrow();
        before = Snapshot(parent, execution);
        AssertFailure(Recover(parent, execution, reviewer, [Child(parent)], Hierarchy([parent, .. created])),
            parent, execution, before);
    }

    [Fact]
    public void Recovery_ChildLinksRemainImmutableInReviewHydrationAndAuditSnapshots()
    {
        var (parent, execution, reviewer) = Pending(WorkExecutionOutcome.Failed);
        var (_, review, children, events) = Recover(parent, execution, reviewer, [Child(parent)],
            Hierarchy(parent)).ToValueOrThrow();
        var original = review.RecoveryChildIds;
        var hydrated = Hydrate(review, original).ToValueOrThrow();
        var reviewEvent = Assert.IsType<WorkReviewRecorded>(events[0]);
        original[0] = new(Guid.NewGuid());
        review.RecoveryChildIds[0] = new(Guid.NewGuid());
        hydrated.RecoveryChildIds[0] = new(Guid.NewGuid());
        reviewEvent.RecoveryChildIds[0] = new(Guid.NewGuid());
        Assert.Equal(children.Select(child => child.Id), review.RecoveryChildIds);
        Assert.Equal(review.RecoveryChildIds, hydrated.RecoveryChildIds);
        Assert.Equal(review.RecoveryChildIds, reviewEvent.RecoveryChildIds);
        Assert.True(Hydrate(review, []).IsFailure);
        Assert.True(Hydrate(review, [default]).IsFailure);
        Assert.True(Hydrate(review, [parent.Id]).IsFailure);
        Assert.True(Hydrate(review, [children[0].Id, children[0].Id]).IsFailure);
    }

    [Fact]
    public void Recovery_UsesDistinctActiveReviewerAndOneLoadedParentVersionIncrease()
    {
        var (parent, execution, _) = Pending(WorkExecutionOutcome.Abandoned);
        parent = Copy(parent, parent.Status, 7);
        var reviewer = WorkActor.New(new(Guid.NewGuid()), WorkActorKind.Human, "Other reviewer",
            null, 1, true).ToValueOrThrow();
        var context = Context with { ActorId = reviewer.Id };
        var (_, review, children, events) = parent.ReviewFailedExecutionAndDecompose(
            execution, reviewer, "Cause", "Repair recommendation", "These repairs resolve the failure",
            true, [Child(parent)], Hierarchy(parent), context).ToValueOrThrow();

        Assert.False(review.IsSelfReview);
        Assert.Equal(reviewer.Id, review.ReviewerId);
        Assert.Equal(8, parent.Version);
        Assert.All(events.Cast<WorkDomainEvent>().Where(domainEvent => domainEvent.AggregateId == parent.Id.Value),
            domainEvent => Assert.Equal(8, domainEvent.Version));
        Assert.All(events.Cast<WorkDomainEvent>(), domainEvent => Assert.Equal(reviewer.Id, domainEvent.ActorId));
        parent.SetTitle("Reviewed parent", context).ToValueOrThrow();
        Assert.Equal(8, parent.Version);
        Assert.Equal(children.Select(child => child.Id), parent.Dependencies);
    }

    private static Result<WorkReview> Hydrate(WorkReview review, WorkItemId[] childIds) =>
        WorkReview.New(review.Id, review.WorkItemId, review.ExecutionId, review.ExecutorId,
            review.ReviewerId, review.IsSelfReview, review.ExecutionOutcome, review.Verdict,
            review.CriterionResults, review.Cause, review.Recommendation, review.RecoveryDecision,
            review.RecoveryReason, review.Version, review.ReviewedAt, childIds);

    private static Result<(WorkItem, WorkReview, WorkItem[], Event[])> Recover(
        WorkItem parent, WorkExecution execution, WorkActor reviewer,
        WorkItemChildSpecification[] children, WorkItemHierarchySnapshot hierarchy) =>
        parent.ReviewFailedExecutionAndDecompose(execution, reviewer, "Failure cause",
            "Implement these repairs", "The specified repairs resolve the failure", true,
            children, hierarchy, Context);

    private static void AssertFailure(Result<(WorkItem, WorkReview, WorkItem[], Event[])> result,
        WorkItem parent, WorkExecution execution, string before)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value.Item1);
        Assert.Null(result.Value.Item2);
        Assert.Null(result.Value.Item3);
        Assert.Null(result.Value.Item4);
        Assert.Equal(before, Snapshot(parent, execution));
    }

    private static string Snapshot(WorkItem parent, WorkExecution execution) =>
        JsonSerializer.Serialize(new { Parent = parent, Execution = execution });

    private static WorkItemHierarchySnapshot Hierarchy(params WorkItem[] items) =>
        WorkItemHierarchySnapshot.Create(items, items.Select(item => item.Id)).ToValueOrThrow();

    private static WorkItemChildSpecification Child(WorkItem parent) =>
        new(new(Guid.NewGuid()), parent.Id, "Repair", "Repair the cause", WorkItemKind.Implementation,
            [], [new() { Id = new(Guid.NewGuid()), Description = "The repair works",
                VerificationMethod = VerificationMethod.Automated }]);

    private static WorkItem Item(WorkItemStatus status = WorkItemStatus.Ready, WorkItemId[]? dependencies = null) =>
        WorkItem.New(new(Guid.NewGuid()), null, "Parent", "Description", 1, status,
            WorkItemKind.General, dependencies ?? [],
            [new() { Id = new(Guid.NewGuid()), Description = "The parent meets its goal",
                VerificationMethod = VerificationMethod.Manual }],
            Now.AddDays(-1), null, null, 0).ToValueOrThrow();

    private static WorkItem Copy(WorkItem item, WorkItemStatus status, int version = 1) =>
        WorkItem.New(item.Id, item.ParentId, item.Title, item.Description, version, status,
            item.Kind, item.Dependencies, item.VerificationCriteria, item.CreatedAt, item.UpdatedAt,
            status is WorkItemStatus.InProgress or WorkItemStatus.AwaitingReview ? item.CurrentExecutionId : null,
            item.AttemptCount).ToValueOrThrow();

    private static (WorkItem Parent, WorkExecution Execution, WorkActor Reviewer) Pending(
        WorkExecutionOutcome outcome, WorkItemId[]? dependencies = null)
    {
        var reviewer = WorkActor.New(ActorId, WorkActorKind.Human, "Reviewer", null, 1, true).ToValueOrThrow();
        var parent = Item();
        var (_, execution, _) = parent.StartExecution(reviewer, [], null, null,
            Context with { Now = Now }).ToValueOrThrow();
        parent.CompleteExecution(execution, reviewer, outcome, "Attempt summary",
            Context with { Now = Now.AddMinutes(1) }).ToValueOrThrow();
        if (dependencies is not null)
            parent = WorkItem.New(parent.Id, parent.ParentId, parent.Title, parent.Description, 1,
                parent.Status, parent.Kind, dependencies, parent.VerificationCriteria,
                parent.CreatedAt, parent.UpdatedAt, parent.CurrentExecutionId, parent.AttemptCount).ToValueOrThrow();
        return (parent, execution, reviewer);
    }
}
