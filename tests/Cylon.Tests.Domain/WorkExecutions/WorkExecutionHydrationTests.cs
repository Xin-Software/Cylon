using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Xin.Libs.Results;

namespace Cylon.Tests.Domain.WorkExecutions;

public class WorkExecutionHydrationTests
{
    private static readonly DateTimeOffset StartedAt = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(WorkActorKind.Human, null, null)]
    [InlineData(WorkActorKind.Agent, "actual-provider", "actual-model")]
    public void New_ValidOpenExecutionRestoresAllFields(WorkActorKind kind, string? provider, string? model)
    {
        var execution = NewExecution(kind: kind, provider: provider, model: model).ToValueOrThrow();

        Assert.Equal(Id, execution.Id);
        Assert.Equal(ItemId, execution.WorkItemId);
        Assert.Equal(ExecutorId, execution.ExecutorId);
        Assert.Equal(kind, execution.ExecutorKind);
        Assert.Equal(3, execution.AttemptNumber);
        Assert.Equal(provider, execution.Provider);
        Assert.Equal(model, execution.Model);
        Assert.Equal(41, execution.Version);
        Assert.Equal(StartedAt, execution.StartedAt);
        Assert.False(execution.IsCompleted);
        Assert.Null(execution.CompletedAt);
        Assert.Null(execution.Outcome);
        Assert.Null(execution.Summary);
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Succeeded)]
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    public void New_ValidCompletedExecutionRestoresImmutableState(WorkExecutionOutcome outcome)
    {
        var completedAt = StartedAt.AddHours(1);
        var execution = NewExecution(completedAt: completedAt, outcome: outcome, summary: "Stored summary")
            .ToValueOrThrow();

        Assert.True(execution.IsCompleted);
        Assert.Equal(completedAt, execution.CompletedAt);
        Assert.Equal(outcome, execution.Outcome);
        Assert.Equal("Stored summary", execution.Summary);
        Assert.True(execution.PrepareCompletion(WorkExecutionOutcome.Failed, "Changed", completedAt,
            CallerAttribution.UnknownLegacy()).IsFailure);
        Assert.Equal(41, execution.Version);
        Assert.Equal(outcome, execution.Outcome);
        Assert.Equal("Stored summary", execution.Summary);
    }

    [Theory]
    [InlineData("execution")]
    [InlineData("item")]
    [InlineData("executor")]
    public void New_RejectsEmptyIdentities(string identity)
    {
        AssertFailure(WorkExecution.New(identity == "execution" ? default : Id,
            identity == "item" ? default : ItemId, identity == "executor" ? default : ExecutorId,
            WorkActorKind.Human, 1, null, null, 1, StartedAt, null, null, null));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, -1)]
    public void New_RejectsInvalidAttemptOrVersion(int attempt, int version)
    {
        AssertFailure(NewExecution(attempt: attempt, version: version));
    }

    [Theory]
    [InlineData(WorkActorKind.Agent, null, "model")]
    [InlineData(WorkActorKind.Agent, "provider", " ")]
    [InlineData(WorkActorKind.Human, "", null)]
    [InlineData(WorkActorKind.Human, null, "model")]
    [InlineData((WorkActorKind)0, null, null)]
    public void New_RejectsInvalidActorMetadata(WorkActorKind kind, string? provider, string? model)
    {
        AssertFailure(NewExecution(kind: kind, provider: provider, model: model));
    }

    [Theory]
    [InlineData(false, WorkExecutionOutcome.Succeeded, null)]
    [InlineData(false, null, "Summary")]
    [InlineData(true, null, "Summary")]
    [InlineData(true, WorkExecutionOutcome.Succeeded, null)]
    [InlineData(true, WorkExecutionOutcome.Failed, " ")]
    [InlineData(true, (WorkExecutionOutcome)0, "Summary")]
    public void New_RequiresCompleteEndMetadataTogether(
        bool hasEnd, WorkExecutionOutcome? outcome, string? summary)
    {
        AssertFailure(NewExecution(completedAt: hasEnd ? StartedAt : null, outcome: outcome, summary: summary));
    }

    [Fact]
    public void CompletionPreparationRejectsInvalidProposedStateWithoutMutation()
    {
        var now = new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);
        var execution = WorkExecution.New(new WorkExecutionId(Guid.NewGuid()), new WorkItemId(Guid.NewGuid()),
            new WorkActorId(Guid.NewGuid()), WorkActorKind.Human, 1, null, null, 1, now, null, null, null)
            .ToValueOrThrow();

        var result = execution.PrepareCompletion(WorkExecutionOutcome.Succeeded, "Done", now, null!);

        Assert.IsType<ValidationError>(result.Error);
        Assert.False(execution.IsCompleted);
        Assert.Equal(1, execution.Version);
        Assert.Null(execution.CompletionAttribution);
    }

    [Fact]
    public void New_RejectsDefaultStartAndEndBeforeStart()
    {
        AssertFailure(NewExecution(startedAt: default(DateTimeOffset)));
        AssertFailure(NewExecution(completedAt: StartedAt.AddTicks(-1),
            outcome: WorkExecutionOutcome.Succeeded, summary: "Summary"));
        AssertFailure(NewExecution(completedAt: default(DateTimeOffset),
            outcome: WorkExecutionOutcome.Succeeded, summary: "Summary"));
    }

    [Fact]
    public void LoadedExecution_FirstCompletionIncreasesStoredVersionOnce()
    {
        var execution = NewExecution().ToValueOrThrow();
        var item = WorkItem.New(ItemId, null, "Title", "Description", 9, WorkItemStatus.InProgress,
            WorkItemKind.General, [], [], StartedAt.AddDays(-1), StartedAt, Id, 3).ToValueOrThrow();
        var actor = WorkActor.New(ExecutorId, WorkActorKind.Human, "Executor", null, 1, true).ToValueOrThrow();

        item.CompleteExecution(execution, actor, WorkExecutionOutcome.Succeeded, "Summary",
            new MutationContext(ExecutorId, StartedAt)).ToValueOrThrow();

        Assert.Equal(42, execution.Version);
        Assert.Equal(10, item.Version);
        Assert.True(item.CompleteExecution(execution, actor, WorkExecutionOutcome.Failed, "Changed",
            new MutationContext(ExecutorId, StartedAt)).IsFailure);
        Assert.Equal(42, execution.Version);
        Assert.Equal(10, item.Version);
    }

    private static readonly WorkExecutionId Id = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));
    private static readonly WorkItemId ItemId = new(Guid.Parse("00000000-0000-0000-0000-000000000002"));
    private static readonly WorkActorId ExecutorId = new(Guid.Parse("00000000-0000-0000-0000-000000000003"));

    private static Result<WorkExecution> NewExecution(
        WorkActorKind kind = WorkActorKind.Human, string? provider = null, string? model = null,
        int attempt = 3, int version = 41, DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null, WorkExecutionOutcome? outcome = null, string? summary = null) =>
        WorkExecution.New(Id, ItemId, ExecutorId, kind, attempt, provider, model, version,
            startedAt ?? StartedAt, completedAt, outcome, summary);

    private static void AssertFailure(Result<WorkExecution> result)
    {
        Assert.True(result.IsFailure);
        Assert.IsType<ValidationError>(result.Error);
        Assert.Null(result.Value);
    }
}
