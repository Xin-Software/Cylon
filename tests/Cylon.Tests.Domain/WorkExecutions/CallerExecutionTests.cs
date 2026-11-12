using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using System.Text.Json;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkExecutions;

public class CallerExecutionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AttributionKind.Human, null, null)]
    [InlineData(AttributionKind.Agent, " provider ", " model ")]
    public void StartAndDifferentCallerCompletion_PreserveSeparateClaims(
        AttributionKind kind, string? provider, string? model)
    {
        var start = Context(kind, "start");
        var completion = Context(kind == AttributionKind.Human ? AttributionKind.Agent : AttributionKind.Human,
            "completion", Now.AddMinutes(1));
        var (item, execution, startEvents) = WorkExecutionTests.Item().StartExecution(
            [], provider, model, start).ToValueOrThrow();

        var (_, _, events) = item.CompleteExecution(execution, WorkExecutionOutcome.Succeeded,
            "Complete", completion).ToValueOrThrow();

        Assert.Equal(start.Attribution, execution.StartAttribution);
        Assert.Equal(completion.Attribution, execution.CompletionAttribution);
        Assert.Equal(provider, execution.Provider);
        Assert.Equal(model, execution.Model);
        Assert.Null(execution.LegacyExecutorId);
        Assert.Null(execution.LegacyExecutorKind);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
        Assert.Equal(1, item.AttemptCount);
        Assert.All(startEvents.Cast<WorkDomainEvent>(), e =>
        {
            Assert.Equal(start.Attribution, e.Attribution);
            Assert.Null(e.ActorId);
        });
        Assert.All(events.Cast<WorkDomainEvent>(), e =>
        {
            Assert.Equal(completion.Attribution, e.Attribution);
            Assert.Null(e.ActorId);
        });
        var completed = Assert.IsType<WorkExecutionCompleted>(events[0]);
        Assert.Equal(start.Attribution, completed.StartAttribution);
        Assert.Equal(completion.Attribution, completed.CompletionAttribution);
        Assert.Null(completed.ExecutorId);
        Assert.Null(Assert.IsType<WorkItemExecutionStarted>(startEvents[1]).ExecutorId);
        Assert.Null(Assert.IsType<WorkItemExecutionCompleted>(events[1]).ExecutorId);
        Assert.True(item.CompleteExecution(execution, WorkExecutionOutcome.Failed, "Again", start).IsFailure);
        Assert.Equal(completion.Attribution, execution.CompletionAttribution);
    }

    [Theory]
    [InlineData(AttributionKind.Agent, null, "model")]
    [InlineData(AttributionKind.Agent, " ", "model")]
    [InlineData(AttributionKind.Agent, "provider", null)]
    [InlineData(AttributionKind.Agent, "provider", "\t")]
    [InlineData(AttributionKind.Human, "", null)]
    [InlineData(AttributionKind.Human, null, "model")]
    public void Start_RejectsInvalidMetadataWithoutChangingItem(
        AttributionKind kind, string? provider, string? model)
    {
        var item = WorkExecutionTests.Item();
        Assert.True(item.StartExecution([], provider, model, Context(kind)).IsFailure);
        Assert.Equal(WorkItemStatus.Ready, item.Status);
        Assert.Equal(0, item.AttemptCount);
        Assert.Null(item.CurrentExecutionId);
        Assert.Equal(1, item.Version);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Succeeded)]
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    public void CompleteLegacyAttempt_RequiresNoActorAndKeepsHistoricalFields(WorkExecutionOutcome outcome)
    {
        var item = WorkExecutionTests.Item(WorkItemStatus.InProgress);
        var legacyId = new WorkActorId(Guid.NewGuid());
        var execution = WorkExecution.New(item.CurrentExecutionId!.Value, item.Id, legacyId,
            WorkActorKind.Agent, item.AttemptCount, "provider", "model", 7, Now, null, null, null)
            .ToValueOrThrow();

        item.CompleteExecution(execution, outcome, "Settled", Context(AttributionKind.Human))
            .ToValueOrThrow();

        Assert.Equal(legacyId, execution.LegacyExecutorId);
        Assert.Equal(legacyId, execution.ExecutorId);
        Assert.Equal(WorkActorKind.Agent, execution.LegacyExecutorKind);
        Assert.Equal(AttributionKind.Agent, execution.StartAttribution.Kind);
        Assert.Equal(AttributionSource.Legacy, execution.StartAttribution.Source);
        Assert.Null(execution.StartAttribution.Label);
        Assert.Equal(AttributionSource.Caller, execution.CompletionAttribution!.Source);
        Assert.Equal("provider", execution.Provider);
        Assert.Equal("model", execution.Model);
        Assert.Equal(8, execution.Version);
        Assert.Equal(WorkItemStatus.AwaitingReview, item.Status);
    }

    [Fact]
    public void Start_RequiresCallerContextAndValidTime()
    {
        var item = WorkExecutionTests.Item();
        Assert.True(item.StartExecution([], null, null, null!).IsFailure);
        Assert.True(item.StartExecution([], null, null,
            new MutationContext(new WorkActorId(Guid.NewGuid()), Now)).IsFailure);
        Assert.True(item.StartExecution([], null, null, Context(AttributionKind.Human, now: default(DateTimeOffset))).IsFailure);
        Assert.True(item.StartExecution([], null, null, Context(AttributionKind.Human, now: Now.AddDays(-2))).IsFailure);
        Assert.Equal(WorkItemStatus.Ready, item.Status);
    }

    [Theory]
    [InlineData(WorkItemStatus.Ready, 0)]
    [InlineData(WorkItemStatus.Rejected, 2)]
    public void Start_AdvancesCurrentAttempt(WorkItemStatus status, int attempts)
    {
        var (item, execution, _) = WorkExecutionTests.Item(status, attempts).StartExecution(
            [], null, null, Context(AttributionKind.Human)).ToValueOrThrow();
        Assert.Equal(WorkItemStatus.InProgress, item.Status);
        Assert.Equal(attempts + 1, item.AttemptCount);
        Assert.Equal(item.AttemptCount, execution.AttemptNumber);
        Assert.Equal(execution.Id, item.CurrentExecutionId);
    }

    [Theory]
    [InlineData(WorkItemStatus.Backlog)]
    [InlineData(WorkItemStatus.Blocked)]
    [InlineData(WorkItemStatus.Done)]
    [InlineData(WorkItemStatus.Cancelled)]
    [InlineData(WorkItemStatus.InProgress)]
    [InlineData(WorkItemStatus.AwaitingReview)]
    public void Start_RejectsInvalidStatusWithoutChanges(WorkItemStatus status)
    {
        var item = WorkExecutionTests.Item(status);
        var before = JsonSerializer.Serialize(item);
        Assert.True(item.StartExecution([], null, null, Context(AttributionKind.Human)).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(item));
    }

    [Fact]
    public void Start_RequiresExactDoneDependenciesInSamePlan()
    {
        var dependency = WorkExecutionTests.Item(WorkItemStatus.Done, id: 2);
        var item = WorkExecutionTests.Item(dependencies: [dependency.Id]);
        var otherPlan = WorkItem.New(dependency.Id, null, "Dependency", "Description", 1,
            WorkItemStatus.Done, WorkItemKind.General, [], [], Now.AddDays(-1), null, null, 0,
            new Cylon.Domain.Plans.PlanId(Guid.NewGuid())).ToValueOrThrow();
        WorkItem[][] invalid = [[], [dependency, dependency], [null!],
            [WorkExecutionTests.Item(WorkItemStatus.Done, id: 3)],
            [WorkExecutionTests.Item(id: 2)], [otherPlan]];
        var before = JsonSerializer.Serialize(item);
        foreach (var dependencies in invalid)
        {
            Assert.True(item.StartExecution(dependencies, null, null, Context(AttributionKind.Human)).IsFailure);
            Assert.Equal(before, JsonSerializer.Serialize(item));
        }
        Assert.True(item.StartExecution(null!, null, null, Context(AttributionKind.Human)).IsFailure);
        Assert.True(item.StartExecution([dependency], null, null, Context(AttributionKind.Human)).IsSuccess);
    }

    [Theory]
    [InlineData("item")]
    [InlineData("execution")]
    [InlineData("attempt")]
    [InlineData("status")]
    public void Complete_RequiresMatchingCurrentAttemptWithoutChanges(string mismatch)
    {
        var item = WorkExecutionTests.Item(mismatch == "status"
            ? WorkItemStatus.AwaitingReview : WorkItemStatus.InProgress);
        var context = Context(AttributionKind.Human);
        var execution = WorkExecution.New(
            mismatch == "execution" ? new WorkExecutionId(Guid.NewGuid()) : item.CurrentExecutionId!.Value,
            mismatch == "item" ? new WorkItemId(Guid.NewGuid()) : item.Id,
            context.Attribution!, mismatch == "attempt" ? 2 : 1, null, null, 1, Now, null, null, null, null)
            .ToValueOrThrow();
        var before = JsonSerializer.Serialize(item);
        var executionBefore = JsonSerializer.Serialize(execution);
        Assert.True(item.CompleteExecution(execution, WorkExecutionOutcome.Succeeded, "Complete", context).IsFailure);
        Assert.Equal(before, JsonSerializer.Serialize(item));
        Assert.Equal(executionBefore, JsonSerializer.Serialize(execution));
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Succeeded, null)]
    [InlineData(WorkExecutionOutcome.Succeeded, " ")]
    [InlineData((WorkExecutionOutcome)999, "Complete")]
    public void Complete_RejectsInvalidOutcomeAndSummary(WorkExecutionOutcome outcome, string? summary)
    {
        var (item, execution, _) = WorkExecutionTests.Item().StartExecution(
            [], null, null, Context(AttributionKind.Human)).ToValueOrThrow();
        Assert.True(item.CompleteExecution(execution, outcome, summary!, Context(AttributionKind.Agent)).IsFailure);
        Assert.Null(execution.CompletionAttribution);
        Assert.Null(execution.CompletedAt);
        Assert.Equal(WorkItemStatus.InProgress, item.Status);
    }

    [Fact]
    public void Complete_RejectsInvalidContextsAndTimesWithoutChanges()
    {
        var (item, execution, _) = WorkExecutionTests.Item().StartExecution(
            [], null, null, Context(AttributionKind.Human)).ToValueOrThrow();
        MutationContext?[] invalid = [null, new(new WorkActorId(Guid.NewGuid()), Now),
            Context(AttributionKind.Agent, now: default(DateTimeOffset)),
            Context(AttributionKind.Agent, now: Now.AddTicks(-1))];
        var before = JsonSerializer.Serialize(item);
        foreach (var context in invalid)
        {
            Assert.True(item.CompleteExecution(execution, WorkExecutionOutcome.Succeeded, "Complete", context!).IsFailure);
            Assert.Equal(before, JsonSerializer.Serialize(item));
            Assert.Null(execution.CompletedAt);
            Assert.Null(execution.CompletionAttribution);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompletionOverflow_PreservesBothAggregates(bool itemOverflow)
    {
        var item = WorkExecutionTests.Item(WorkItemStatus.InProgress,
            version: itemOverflow ? int.MaxValue : 1);
        var execution = WorkExecution.New(item.CurrentExecutionId!.Value, item.Id,
            Context(AttributionKind.Human).Attribution!, 1, null, null,
            itemOverflow ? 1 : int.MaxValue, Now, null, null, null, null).ToValueOrThrow();
        var itemBefore = JsonSerializer.Serialize(item);
        var executionBefore = JsonSerializer.Serialize(execution);
        Assert.True(item.CompleteExecution(execution, WorkExecutionOutcome.Succeeded, "Complete",
            Context(AttributionKind.Agent)).IsFailure);
        Assert.Equal(itemBefore, JsonSerializer.Serialize(item));
        Assert.Equal(executionBefore, JsonSerializer.Serialize(execution));
    }

    [Fact]
    public void Start_RejectsAttemptOverflow()
    {
        var item = WorkExecutionTests.Item(attempts: int.MaxValue);
        Assert.True(item.StartExecution([], null, null, Context(AttributionKind.Human)).IsFailure);
        Assert.Equal(int.MaxValue, item.AttemptCount);
        Assert.Null(item.CurrentExecutionId);
    }

    [Theory]
    [InlineData(AttributionKind.Human, AttributionSource.Caller)]
    [InlineData(AttributionKind.Agent, AttributionSource.Legacy)]
    public void Hydration_RejectsClaimsThatConflictWithHistoricalKind(
        AttributionKind kind, AttributionSource source)
    {
        var claim = source == AttributionSource.Caller
            ? CallerAttribution.CreateCaller(kind, null).ToValueOrThrow()
            : CallerAttribution.CreateLegacy(kind, null).ToValueOrThrow();
        var result = WorkExecution.New(new WorkExecutionId(Guid.NewGuid()),
            new WorkItemId(Guid.NewGuid()), claim, 1,
            kind == AttributionKind.Agent ? "provider" : null,
            kind == AttributionKind.Agent ? "model" : null,
            1, Now, null, null, null, null, new WorkActorId(Guid.NewGuid()), WorkActorKind.Human);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Hydration_RestoresBothClaimsAndRequiresCompletionClaim()
    {
        var start = Context(AttributionKind.Agent, "start").Attribution!;
        var completion = Context(AttributionKind.Human, "completion").Attribution!;
        var id = new WorkExecutionId(Guid.NewGuid());
        var itemId = new WorkItemId(Guid.NewGuid());
        var execution = WorkExecution.New(id, itemId, start, 3, "provider", "model", 7,
            Now, Now.AddMinutes(1), WorkExecutionOutcome.Succeeded, "Stored", completion).ToValueOrThrow();
        Assert.Equal(start, execution.StartAttribution);
        Assert.Equal(completion, execution.CompletionAttribution);
        Assert.Equal(7, execution.Version);
        Assert.True(WorkExecution.New(id, itemId, start, 3, "provider", "model", 7,
            Now, Now.AddMinutes(1), WorkExecutionOutcome.Succeeded, "Stored", null).IsFailure);
        Assert.True(WorkExecution.New(id, itemId, start, 3, "provider", "model", 7,
            Now, null, null, null, completion).IsFailure);
    }

    private static MutationContext Context(AttributionKind kind, string? label = null, DateTimeOffset? now = null) =>
        MutationContext.ForCaller(CallerAttribution.CreateCaller(kind, label).ToValueOrThrow(), now ?? Now);
}
