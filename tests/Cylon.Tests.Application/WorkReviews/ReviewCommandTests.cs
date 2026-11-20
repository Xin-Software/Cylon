using Cylon.Application.Auditing;
using Cylon.Application.WorkActors;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Application.WorkReviews;
using Cylon.Application;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using CancelWorkItemCommand = Cylon.Application.Contracts.WorkItems.CancelWorkItemCommand;
using CompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using CreateAgentProfileCommand = Cylon.Application.Contracts.WorkActors.CreateAgentProfileCommand;
using CreateWorkActorCommand = Cylon.Application.Contracts.WorkActors.CreateWorkActorCommand;
using CreateWorkItemCommand = Cylon.Application.Contracts.WorkItems.CreateWorkItemCommand;
using DecomposeWorkItemCommand = Cylon.Application.Contracts.WorkItems.DecomposeWorkItemCommand;
using DomainMutationContext = Cylon.Domain.MutationContext;
using ContractAttributionKind = Cylon.Application.Contracts.AttributionKind;
using ContractAttributionSource = Cylon.Application.Contracts.AttributionSource;
using ContractCallerAttribution = Cylon.Application.Contracts.CallerAttribution;
using DomainRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using ContractRecoveryDecision = Cylon.Application.Contracts.WorkReviews.WorkRecoveryDecision;
using MarkWorkItemReadyCommand = Cylon.Application.Contracts.WorkItems.MarkWorkItemReadyCommand;
using RecordFailedWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewCommand;
using RecordSuccessfulWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordSuccessfulWorkReviewCommand;
using SetWorkItemDependenciesCommand = Cylon.Application.Contracts.WorkItems.SetWorkItemDependenciesCommand;
using SetWorkItemVerificationCriteriaCommand = Cylon.Application.Contracts.WorkItems.SetWorkItemVerificationCriteriaCommand;
using StartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;
using AgentProfileIdResponse = Cylon.Application.Contracts.WorkActors.AgentProfileIdResponse;
using WorkActorIdResponse = Cylon.Application.Contracts.WorkActors.WorkActorIdResponse;
using WorkExecutionIdResponse = Cylon.Application.Contracts.WorkExecutions.WorkExecutionIdResponse;
using WorkItemIdResponse = Cylon.Application.Contracts.WorkItems.WorkItemIdResponse;
using WorkItemIdsResponse = Cylon.Application.Contracts.WorkItems.WorkItemIdsResponse;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;
using ContractWorkItemChildSpecification = Cylon.Application.Contracts.WorkItems.WorkItemChildSpecification;
using ContractReviewCriterionInput = Cylon.Application.Contracts.WorkReviews.WorkReviewCriterionInput;

namespace Cylon.Tests.Application.WorkReviews;

public sealed class ReviewCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly DomainMutationContext Provisioning = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));
    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task FullCommandPath_RejectsRetriesApproves_AndReopensImmutableReviewTrail()
    {
        WorkReviewId rejectedId;
        WorkReviewId approvedId;
        WorkItemId itemId;
        WorkExecutionId firstExecution;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var (item, actor, criterion) = await Seed(sp);
            itemId = item;
            var bus = sp.GetRequiredService<ICommandBus>();
            var context = Provisioning with { ActorId = actor };
            firstExecution = await Execute(bus, item, context, DomainWorkExecutionOutcome.Succeeded);
            var rejected = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(item.Value, firstExecution.Value, [new ContractReviewCriterionInput(criterion.Value, false)],
                    ContractContext(context)));
            Assert.True(rejected.IsSuccess, rejected.Error?.ToString());
            rejectedId = new WorkReviewId(rejected.ToValueOrThrow().Id);
            Assert.Equal(DomainWorkItemStatus.Rejected, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!.Status);
            var retry = await Execute(bus, item, context, DomainWorkExecutionOutcome.Succeeded);
            var approved = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(item.Value, retry.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                    ContractContext(context)));
            Assert.True(approved.IsSuccess, approved.Error?.ToString());
            approvedId = new WorkReviewId(approved.ToValueOrThrow().Id);
        }
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var services = reopenedScope.ServiceProvider;
        var reviews = services.GetRequiredService<IStore<WorkReview, WorkReviewId>>();
        var rejectedReview = (await reviews.LoadAsync(rejectedId)).Value!;
        var approvedReview = (await reviews.LoadAsync(approvedId)).Value!;
        Assert.Equal(firstExecution, rejectedReview.ExecutionId);
        Assert.Equal(WorkReviewVerdict.Rejected, rejectedReview.Verdict);
        Assert.Equal(WorkReviewVerdict.Approved, approvedReview.Verdict);
        Assert.Null(approvedReview.IsSelfReview);
        Assert.Null(approvedReview.LegacyReviewerId);
        Assert.Equal("review operator", approvedReview.ReviewAttribution!.Label);
        Assert.Equal("Criterion", approvedReview.CriterionResults.Single().Description);
        var itemAfter = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
        Assert.Equal(DomainWorkItemStatus.Done, itemAfter.Status);
        Assert.Null(itemAfter.CurrentExecutionId);
        Assert.Equal(2, itemAfter.AttemptCount);
        var audit = services.GetRequiredService<IAuditLog>();
        Assert.Single(await audit.ReadAsync(rejectedId.Value));
        var reviewEntry = Assert.Single(await audit.ReadAsync(approvedId.Value));
        Assert.Contains("\"IsSelfReview\":null", reviewEntry.SerializedPayload);
        Assert.Equal(9, (await audit.ReadAsync(itemId.Value)).Count);
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM work_reviews"));
    }

    [Theory]
    [InlineData(DomainWorkExecutionOutcome.Failed, DomainRecoveryDecision.Retry, DomainWorkItemStatus.Ready)]
    [InlineData(DomainWorkExecutionOutcome.Abandoned, DomainRecoveryDecision.Retry, DomainWorkItemStatus.Ready)]
    [InlineData(DomainWorkExecutionOutcome.Failed, DomainRecoveryDecision.Unresolved, DomainWorkItemStatus.Blocked)]
    [InlineData(DomainWorkExecutionOutcome.Abandoned, DomainRecoveryDecision.Cancel, DomainWorkItemStatus.Cancelled)]
    public async Task FailureReview_PersistsOutcomeAndRecovery(
        DomainWorkExecutionOutcome outcome, DomainRecoveryDecision recovery, DomainWorkItemStatus expected)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, outcome);
        var result = await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, recovery.ToContract(), "Cause", "Recommendation", "Reason",
                ContractContext(context)));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        var review = (await sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>()
            .LoadAsync(new WorkReviewId(result.ToValueOrThrow().Id))).Value!;
        Assert.Equal(outcome, review.ExecutionOutcome);
        Assert.Equal(recovery, review.RecoveryDecision);
        Assert.Null(review.CriterionResults.Single().Passed);
        var updated = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(expected, updated.Status);
        Assert.Null(updated.CurrentExecutionId);
        if (recovery == DomainRecoveryDecision.Retry)
            Assert.True((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Value, null, null, ContractContext(context)))).IsSuccess);
    }

    [Theory]
    [InlineData(false, DomainWorkExecutionOutcome.Succeeded)]
    [InlineData(true, DomainWorkExecutionOutcome.Succeeded)]
    [InlineData(false, DomainWorkExecutionOutcome.Failed)]
    [InlineData(true, DomainWorkExecutionOutcome.Abandoned)]
    public async Task ReviewFailure_RollsBackItemReviewAndAudit(bool appendFailure, DomainWorkExecutionOutcome outcome)
    {
        using var provider = Provider(services =>
        {
            services.AddScoped<FailureState>();
            services.AddKeyedScoped<IEventHandler, LaterFailureHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, criterion) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, outcome);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        sp.GetRequiredService<FailureState>().Enabled = !appendFailure;
        if (appendFailure)
            Sql("""
                CREATE TRIGGER injected_review_failure BEFORE INSERT ON audit_entries
                WHEN NEW.event_type LIKE '%WorkItemReviewRecorded'
                BEGIN SELECT RAISE(ABORT, 'Injected audit failure'); END;
                """);
        async Task<Result<WorkReviewIdResponse>> Send() => outcome == DomainWorkExecutionOutcome.Succeeded
            ? await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                    ContractContext(context)))
            : await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
                new(item.Value, execution.Value, ContractRecoveryDecision.Retry, "Cause", "Recommendation", null,
                    ContractContext(context)));
        if (appendFailure)
            await Assert.ThrowsAsync<SqliteException>(async () => await Send());
        else
            Assert.True((await Send()).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        var unchanged = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(DomainWorkItemStatus.AwaitingReview, unchanged.Status);
        Assert.Equal(execution, unchanged.CurrentExecutionId);
        Assert.Equal(before, await audit.ReadAllAsync());
        sp.GetRequiredService<FailureState>().Enabled = false;
        if (appendFailure)
            Sql("DROP TRIGGER injected_review_failure");
        Assert.True((await Send()).IsSuccess);
    }

    [Fact]
    public async Task Reviews_RejectDuplicateExecutionAndAllDatabaseMutationForms()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, criterion) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, DomainWorkExecutionOutcome.Succeeded);
        var recorded = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, false)],
                ContractContext(context)));
        Assert.True(recorded.IsSuccess);
        var store = sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>();
        var review = (await store.LoadAsync(new WorkReviewId(recorded.ToValueOrThrow().Id))).Value!;
        var duplicate = WorkReview.NewCaller(new WorkReviewId(Guid.NewGuid()), review.WorkItemId, review.ExecutionId,
            review.LegacyExecutorId, review.ReviewAttribution!, review.ExecutionOutcome, review.Verdict,
            review.CriterionResults, review.Cause, review.Recommendation, review.RecoveryDecision,
            review.RecoveryReason, 1, review.ReviewedAt).Value!;
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct => Task.FromResult(store.Add(duplicate)))).IsFailure);
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct => store.SaveAsync(duplicate, ct))).IsFailure);
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_reviews SET payload = 'changed'"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM work_reviews"));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO work_reviews
            SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload FROM work_reviews
            """));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO work_reviews
            SELECT 'replacement', version, work_item_id, execution_id, executor_id, reviewer_id, payload FROM work_reviews
            """));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(context)))).IsFailure);
    }

    [Fact]
    public async Task Review_RejectsWrongItemAndStaleExecution_ButAcceptsDifferentCallerClaim()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, criterion) = await Seed(sp);
        var (other, _, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, DomainWorkExecutionOutcome.Succeeded);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(other.Value, execution.Value, [], ContractContext(context)))).IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(context, ContractAttributionKind.Agent, "independent reviewer")))).IsSuccess);
        before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(context)))).IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
    }

    [Fact]
    public async Task SuccessfulReview_NullContractCriterionInputs_FailWithoutWrites()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, DomainWorkExecutionOutcome.Succeeded);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();

        var nullArray = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, null!, ContractContext(context)));
        var nullEntry = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, [null!], ContractContext(context)));

        Assert.True(nullArray.IsFailure);
        Assert.True(nullEntry.IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await audit.ReadAllAsync());
        var pending = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(DomainWorkItemStatus.AwaitingReview, pending.Status);
        Assert.Equal(execution, pending.CurrentExecutionId);
    }

    [Fact]
    public async Task FailureDecompositionRecovery_RemainsUnsupportedWithoutPartialWrites()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, DomainWorkExecutionOutcome.Failed);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, ContractRecoveryDecision.Decompose, "Cause", "Recommendation", null,
                ContractContext(context)))).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(DomainWorkItemStatus.AwaitingReview, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentApproval_UsesStoredChildren_AndAllowsCancelledChild(bool cancelChild)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, criterion) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var decomposition = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, [new(Guid.NewGuid(), parent.Value, "Child", "Description",
                DomainWorkItemKind.General.ToContract(), [], [])], ContractContext(context)));
        Assert.True(decomposition.IsSuccess, decomposition.Error?.ToString());
        var child = new WorkItemId(Assert.Single(decomposition.Value!.Ids));
        if (cancelChild)
            Assert.True((await bus.SendAsync<CancelWorkItemCommand, WorkItemIdResponse>(
                new(child.Value, "Not required", ContractContext(context)))).IsSuccess);
        var execution = await Execute(bus, parent, context, DomainWorkExecutionOutcome.Succeeded);
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var approved = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(parent.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(context)));
        Assert.Equal(cancelChild, approved.IsSuccess);
        if (!cancelChild)
        {
            Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
            Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
            Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(parent.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, false)],
                    ContractContext(context)))).IsSuccess);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Decomposition_PersistsNestedChildrenAndSiblingPrerequisitesAtomically(bool failAudit)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var one = new WorkItemId(Guid.NewGuid());
        var two = new WorkItemId(Guid.NewGuid());
        var three = new WorkItemId(Guid.NewGuid());
        DomainWorkItemChildSpecification[] specs =
        [
            new(one, parent, "First", "Description", DomainWorkItemKind.General, [], []),
            new(two, parent, "Second", "Description", DomainWorkItemKind.General, [one], []),
            new(three, one, "Nested", "Description", DomainWorkItemKind.General, [], [])
        ];
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        if (failAudit)
            Sql("""
                CREATE TRIGGER injected_decomposition_failure BEFORE INSERT ON audit_entries
                WHEN NEW.event_type LIKE '%WorkItemCreated' AND NEW.aggregate_id != (SELECT id FROM work_items LIMIT 1)
                BEGIN SELECT RAISE(ABORT, 'Injected child audit failure'); END;
                """);
        var bus = sp.GetRequiredService<ICommandBus>();
        if (failAudit)
        {
            await Assert.ThrowsAsync<SqliteException>(async () =>
                await bus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
                    new(parent.Value, ContractChildren(specs), ContractContext(context))));
            Assert.Equal(before, await audit.ReadAllAsync());
            Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
            Assert.Equal(3, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(parent)).Value!.Version);
            Sql("DROP TRIGGER injected_decomposition_failure");
        }
        var result = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, ContractChildren(specs), ContractContext(context)));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        var ids = Array.ConvertAll(result.Value!.Ids, static id => new WorkItemId(id));
        Assert.Equal(3, ids.Length);
        Assert.DoesNotContain(one, ids);
        Assert.DoesNotContain(two, ids);
        Assert.DoesNotContain(three, ids);
        var store = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var first = (await store.LoadAsync(ids[0])).Value!;
        var second = (await store.LoadAsync(ids[1])).Value!;
        var nested = (await store.LoadAsync(ids[2])).Value!;
        Assert.Equal(parent, first.ParentId);
        Assert.Equal(parent, second.ParentId);
        Assert.Equal(first.Id, nested.ParentId);
        Assert.Equal([first.Id], second.Dependencies);
        Assert.Equal(DomainWorkItemStatus.Backlog, nested.Status);
        Assert.Equal(1, nested.Version);
        Assert.Equal(0, nested.AttemptCount);
        Assert.Null(nested.CurrentExecutionId);
        Assert.Equal(before.Count + 4, (await audit.ReadAllAsync()).Count);
        Assert.Equal(4, (await store.LoadAsync(parent)).Value!.Version);
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var durableStore = reopenedScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        Assert.Equal(first.Id, (await durableStore.LoadAsync(nested.Id)).Value!.ParentId);
        Assert.Equal([first.Id], (await durableStore.LoadAsync(second.Id)).Value!.Dependencies);
    }

    [Fact]
    public async Task ParentPrerequisite_RequiresApprovedChild_AndRejectsCombinedCycleAcrossTrees()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, criterion) = await Seed(sp);
        var (otherRoot, _, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var children = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, [new(Guid.NewGuid(), parent.Value, "Child", "Description",
                DomainWorkItemKind.General.ToContract(), [], [])], ContractContext(context)));
        Assert.True(children.IsSuccess);
        var child = new WorkItemId(Assert.Single(children.Value!.Ids));
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
            new(child.Value, [otherRoot.Value], ContractContext(context)))).IsSuccess);
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
            new(otherRoot.Value, [parent.Value], ContractContext(context)))).IsFailure);
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
            new(child.Value, [], ContractContext(context)))).IsSuccess);
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
            new(parent.Value, [child.Value], ContractContext(context)))).IsSuccess);
        Assert.True((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(parent.Value, null, null, ContractContext(context)))).IsFailure);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(
            new(child.Value, ContractContext(context)))).IsSuccess);
        var childExecution = await Execute(bus, child, context, DomainWorkExecutionOutcome.Succeeded);
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(child.Value, childExecution.Value, [], ContractContext(context)))).IsSuccess);
        var execution = await Execute(bus, parent, context, DomainWorkExecutionOutcome.Succeeded);
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(parent.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(context)))).IsSuccess);
    }

    [Fact]
    public async Task VersionTwo_UpgradePreservesEveryExistingRow_AndSupportsNewReview()
    {
        WorkItemId item;
        WorkActorId actor;
        VerificationCriterionId criterion;
        WorkExecutionId execution;
        string? itemRows;
        string? executionRows;
        string? actorRows;
        string? auditRows;
        string? profileRows;
        string? dependencyRows;
        using (var provider = Provider(services =>
        {
            services.AddScoped<ICommandHandler<StartWorkExecutionCommand, WorkExecutionIdResponse>,
                Cylon.Tests.Application.WorkExecutions.LegacyReviewExecutionFixture>();
            services.AddScoped<ICommandHandler<CompleteWorkExecutionCommand, WorkExecutionIdResponse>,
                Cylon.Tests.Application.WorkExecutions.LegacyReviewExecutionFixture>();
        }))
        using (var scope = provider.CreateScope())
        {
            (item, actor, criterion) = await Seed(scope.ServiceProvider, legacyMutations: true);
            execution = await ExecuteLegacy(scope.ServiceProvider.GetRequiredService<ICommandBus>(), item, actor,
                DomainWorkExecutionOutcome.Succeeded);
            var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            Assert.True((await bus.SendAsync<CreateAgentProfileCommand, AgentProfileIdResponse>(
                new("Profile", "Provider", "Model", new(Provisioning.ActorId.Value, Provisioning.Now)))).IsSuccess);
            var (dependent, _, _) = await Seed(scope.ServiceProvider, legacyMutations: true);
            Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
                new(dependent.Value, [item.Value],
                    LegacyContext(Provisioning with { ActorId = actor })))).IsSuccess);
            itemRows = (string?)Sql("SELECT group_concat(payload) FROM work_items");
            executionRows = (string?)Sql("SELECT group_concat(payload) FROM work_executions");
            actorRows = (string?)Sql("SELECT group_concat(payload) FROM work_actors");
            auditRows = (string?)Sql("SELECT group_concat(payload) FROM audit_entries");
            profileRows = (string?)Sql("SELECT group_concat(payload) FROM agent_profiles");
            dependencyRows = (string?)Sql("SELECT group_concat(work_item_id || ':' || dependency_id) FROM work_item_dependencies");
        }
        _database.RestoreLegacyAuditSchema();
        _database.RestoreLegacyExecutionSchema();
        Sql("""
            DROP TABLE knowledge_revision_sources;
            DROP TABLE knowledge_revision_tags;
            DROP TABLE knowledge_document_sources;
            DROP TABLE knowledge_document_tags;
            DROP TABLE knowledge_sources;
            DROP TABLE knowledge_tags;
            DROP TABLE knowledge_types;
            DROP TABLE knowledge_documents_fts;
            DROP TABLE knowledge_corpus_meta;
            DROP TABLE knowledge_changes;
            DROP TABLE knowledge_indexing_jobs;
            DROP TABLE knowledge_embeddings;
            DROP TABLE knowledge_aliases;
            DROP TABLE knowledge_source_documents;
            DROP TABLE knowledge_edges;
            DROP TABLE knowledge_edge_history;
            DROP TABLE knowledge_revisions;
            DROP TABLE knowledge_documents;
            DROP TABLE work_reviews;
            DROP TABLE plans;
            PRAGMA user_version = 2
            """);
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        var sp = scope2.ServiceProvider;
        sp.GetRequiredService<IUnitOfWork>();
        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(itemRows, Sql("SELECT group_concat(payload) FROM work_items"));
        Assert.Equal(executionRows, Sql("SELECT group_concat(payload) FROM work_executions"));
        Assert.Equal(actorRows, Sql("SELECT group_concat(payload) FROM work_actors"));
        Assert.Equal(auditRows, Sql("SELECT group_concat(payload) FROM audit_entries"));
        Assert.Equal(profileRows, Sql("SELECT group_concat(payload) FROM agent_profiles"));
        Assert.Equal(dependencyRows, Sql("SELECT group_concat(work_item_id || ':' || dependency_id) FROM work_item_dependencies"));
        Assert.True((await sp.GetRequiredService<ICommandBus>()
            .SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(item.Value, execution.Value, [new ContractReviewCriterionInput(criterion.Value, true)],
                ContractContext(Provisioning with { ActorId = actor, Now = Provisioning.Now.AddMinutes(3) })))).IsSuccess);
    }

    [Fact]
    public async Task HierarchyRead_RequiresTransaction_AndRejectsPayloadIdentityMismatch()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        await Seed(sp);
        var hierarchy = sp.GetRequiredService<IWorkItemHierarchyStore>();
        Assert.True((await hierarchy.LoadAsync()).IsFailure);
        Sql($"UPDATE work_items SET id = '{Guid.NewGuid()}'");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct => hierarchy.LoadAsync(ct)));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DomainWorkExecutionOutcome.Failed)]
    [InlineData(DomainWorkExecutionOutcome.Abandoned)]
    [InlineData(DomainWorkExecutionOutcome.Succeeded)]
    public async Task Decomposition_RejectsActiveExecutionAndEveryPendingOutcome(DomainWorkExecutionOutcome? outcome)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(parent.Value, null, null, ContractContext(context)));
        Assert.True(execution.IsSuccess);
        var executionId = new WorkExecutionId(execution.ToValueOrThrow().Id);
        if (outcome.HasValue)
            Assert.True((await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(parent.Value, executionId.Value, outcome.Value.ToContract(), "Summary",
                    ContractContext(context)))).IsSuccess);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, [new(Guid.NewGuid(), parent.Value, "Child", "Description",
                DomainWorkItemKind.General.ToContract(), [], [])], ContractContext(context)))).IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
    }

    [Fact]
    public async Task Decomposition_RejectsOtherTreeParent_AndStoreRejectsMissingParent()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, _) = await Seed(sp);
        var (other, _, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.True((await sp.GetRequiredService<ICommandBus>().SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, [new(Guid.NewGuid(), other.Value, "Child", "Description",
                DomainWorkItemKind.General.ToContract(), [], [])], ContractContext(context)))).IsFailure);
        var forged = WorkItem.New(new WorkItemId(Guid.NewGuid()), new WorkItemId(Guid.NewGuid()),
            "Child", "Description", 1, DomainWorkItemStatus.Backlog, DomainWorkItemKind.General, [], [],
            context.Now, null, null, 0).Value!;
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct =>
            Task.FromResult(sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(forged)))).IsFailure);
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task StoreSave_RejectsLegacyDependencyOnlyIntentThatCreatesHierarchyDeadlock()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var result = await sp.GetRequiredService<ICommandBus>().SendAsync<DecomposeWorkItemCommand, WorkItemIdsResponse>(
            new(parent.Value, [new(Guid.NewGuid(), parent.Value, "Child", "Description",
                DomainWorkItemKind.General.ToContract(), [], [])], ContractContext(context)));
        Assert.True(result.IsSuccess);
        var child = new WorkItemId(Assert.Single(result.Value!.Ids));
        var store = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var saved = await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var loadedChild = (await store.LoadAsync(child, ct)).Value!;
            var loadedParent = (await store.LoadAsync(parent, ct)).Value!;
            Assert.True(loadedChild.SetDependencies([parent], new WorkItemDependencyGraph([loadedParent]), context).IsSuccess);
            return await store.SaveAsync(loadedChild, ct);
        });
        Assert.True(saved.IsFailure);
        Assert.Empty((await store.LoadAsync(child)).Value!.Dependencies);
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    private ServiceProvider Provider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddCommandHandlersFromAssembly(typeof(CreateWorkItemHandler).Assembly);
        services.AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddSqlitePersistence(_database.Path);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static async Task<(WorkItemId, WorkActorId, VerificationCriterionId)> Seed(
        IServiceProvider sp, bool legacyMutations = false)
    {
        var bus = sp.GetRequiredService<ICommandBus>();
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new("Human", null, new(Provisioning.ActorId.Value, Provisioning.Now)));
        Assert.True(actor.IsSuccess);
        var actorId = new WorkActorId(actor.ToValueOrThrow().Id);
        var context = Provisioning with { ActorId = actorId };
        var mutationContext = legacyMutations ? LegacyContext(context) : ContractContext(context);
        var item = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(
            new("Title", "Description", DomainWorkItemKind.General.ToContract(), mutationContext));
        Assert.True(item.IsSuccess);
        var itemId = new WorkItemId(item.ToValueOrThrow().Id);
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = "Criterion",
            VerificationMethod = VerificationMethod.Manual
        };
        Assert.True((await bus.SendAsync<SetWorkItemVerificationCriteriaCommand, WorkItemIdResponse>(
            new(itemId.Value, [new ContractVerificationCriterion
            {
                Id = criterion.Id.Value,
                Description = criterion.Description,
                VerificationMethod = criterion.VerificationMethod.ToContract(),
                VerificationHint = criterion.VerificationHint
            }], mutationContext))).IsSuccess);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(
            new(itemId.Value, mutationContext))).IsSuccess);
        return (itemId, actorId, criterion.Id);
    }

    private static async Task<WorkExecutionId> Execute(
        ICommandBus bus, WorkItemId item, DomainMutationContext context, DomainWorkExecutionOutcome outcome)
    {
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, null, null, ContractContext(context)));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var executionId = new WorkExecutionId(started.ToValueOrThrow().Id);
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, executionId.Value, outcome.ToContract(), "Summary", ContractContext(context)));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        return executionId;
    }

    private static async Task<WorkExecutionId> ExecuteLegacy(
        ICommandBus bus, WorkItemId item, WorkActorId actor, DomainWorkExecutionOutcome outcome)
    {
        var context = new ContractMutationContext(actor.Value, Provisioning.Now.AddMinutes(1));
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, null, null, context));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var executionId = new WorkExecutionId(started.ToValueOrThrow().Id);
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, executionId.Value, outcome.ToContract(), "Historical summary",
                new ContractMutationContext(actor.Value, Provisioning.Now.AddMinutes(2))));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        return executionId;
    }

    private static ContractMutationContext LegacyContext(DomainMutationContext context) =>
        new(context.ActorId.Value, context.Now);

    private static ContractMutationContext ContractContext(DomainMutationContext context) =>
        ContractContext(context, ContractAttributionKind.Human, "review operator");

    private static ContractMutationContext ContractContext(
        DomainMutationContext context, ContractAttributionKind kind, string label) =>
        ContractMutationContext.ForCaller(
            new ContractCallerAttribution(kind, label, ContractAttributionSource.Caller), context.Now);

    private static ContractWorkItemChildSpecification[] ContractChildren(
        IEnumerable<DomainWorkItemChildSpecification> children) =>
        children.Select(child => new ContractWorkItemChildSpecification(
            child.Id.Value,
            child.ParentId.Value,
            child.Title,
            child.Description,
            child.Kind.ToContract(),
            child.Dependencies.Select(dependency => dependency.Value).ToArray(),
            child.VerificationCriteria.Select(criterion => new ContractVerificationCriterion
            {
                Id = criterion.Id.Value,
                Description = criterion.Description,
                VerificationMethod = criterion.VerificationMethod.ToContract(),
                VerificationHint = criterion.VerificationHint
            }).ToArray())).ToArray();

    private object? Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed class FailureState { public bool Enabled { get; set; } }
    private sealed class LaterFailureHandler(FailureState state) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(Event @event, CancellationToken cancellationToken = default) =>
            Task.FromResult(state.Enabled ? Error.Validation("Injected failure.").ToFailureResult<Unit>() : Result<Unit>.Success());
    }
}
