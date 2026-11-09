using Cylon.Application.Auditing;
using Cylon.Application.WorkActors;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Application.WorkReviews;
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

namespace Cylon.Tests.Application.WorkReviews;

public sealed class ReviewCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly MutationContext Provisioning = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));
    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task FullCommandPath_RejectsRetriesApproves_AndReopensImmutableReviewTrail()
    {
        WorkReviewId rejectedId;
        WorkReviewId approvedId;
        WorkItemId itemId;
        WorkExecutionId firstExecution;
        WorkActorId actorId;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var (item, actor, criterion) = await Seed(sp);
            itemId = item;
            actorId = actor;
            var bus = sp.GetRequiredService<ICommandBus>();
            var context = Provisioning with { ActorId = actor };
            firstExecution = await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
            var rejected = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
                new(item, firstExecution, [new(criterion, false)], context));
            Assert.True(rejected.IsSuccess, rejected.Error?.ToString());
            rejectedId = rejected.Value;
            Assert.Equal(WorkItemStatus.Rejected, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!.Status);
            var retry = await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
            var approved = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
                new(item, retry, [new(criterion, true)], context));
            Assert.True(approved.IsSuccess, approved.Error?.ToString());
            approvedId = approved.Value;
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
        Assert.True(approvedReview.IsSelfReview);
        Assert.Equal(actorId, approvedReview.ReviewerId);
        Assert.Equal("Criterion", approvedReview.CriterionResults.Single().Description);
        var itemAfter = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
        Assert.Equal(WorkItemStatus.Done, itemAfter.Status);
        Assert.Null(itemAfter.CurrentExecutionId);
        Assert.Equal(2, itemAfter.AttemptCount);
        var audit = services.GetRequiredService<IAuditLog>();
        Assert.Single(await audit.ReadAsync(rejectedId.Value));
        var reviewEntry = Assert.Single(await audit.ReadAsync(approvedId.Value));
        Assert.Contains("\"IsSelfReview\":true", reviewEntry.SerializedPayload);
        Assert.Equal(9, (await audit.ReadAsync(itemId.Value)).Count);
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM work_reviews"));
    }

    [Theory]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Retry, WorkItemStatus.Ready)]
    [InlineData(WorkExecutionOutcome.Abandoned, WorkRecoveryDecision.Retry, WorkItemStatus.Ready)]
    [InlineData(WorkExecutionOutcome.Failed, WorkRecoveryDecision.Unresolved, WorkItemStatus.Blocked)]
    [InlineData(WorkExecutionOutcome.Abandoned, WorkRecoveryDecision.Cancel, WorkItemStatus.Cancelled)]
    public async Task FailureReview_PersistsOutcomeAndRecovery(
        WorkExecutionOutcome outcome, WorkRecoveryDecision recovery, WorkItemStatus expected)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, outcome);
        var result = await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewId>(
            new(item, execution, recovery, "Cause", "Recommendation", "Reason", context));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        var review = (await sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>().LoadAsync(result.Value)).Value!;
        Assert.Equal(outcome, review.ExecutionOutcome);
        Assert.Equal(recovery, review.RecoveryDecision);
        Assert.Null(review.CriterionResults.Single().Passed);
        var updated = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(expected, updated.Status);
        Assert.Null(updated.CurrentExecutionId);
        if (recovery == WorkRecoveryDecision.Retry)
            Assert.True((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(new(item, null, null, context))).IsSuccess);
    }

    [Theory]
    [InlineData(false, WorkExecutionOutcome.Succeeded)]
    [InlineData(true, WorkExecutionOutcome.Succeeded)]
    [InlineData(false, WorkExecutionOutcome.Failed)]
    [InlineData(true, WorkExecutionOutcome.Abandoned)]
    public async Task ReviewFailure_RollsBackItemReviewAndAudit(bool appendFailure, WorkExecutionOutcome outcome)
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
        async Task<Result<WorkReviewId>> Send() => outcome == WorkExecutionOutcome.Succeeded
            ? await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(new(item, execution, [new(criterion, true)], context))
            : await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewId>(
                new(item, execution, WorkRecoveryDecision.Retry, "Cause", "Recommendation", null, context));
        if (appendFailure)
            await Assert.ThrowsAsync<SqliteException>(async () => await Send());
        else
            Assert.True((await Send()).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        var unchanged = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(WorkItemStatus.AwaitingReview, unchanged.Status);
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
        var execution = await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
        var recorded = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, false)], context));
        Assert.True(recorded.IsSuccess);
        var store = sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>();
        var review = (await store.LoadAsync(recorded.Value)).Value!;
        var duplicate = WorkReview.New(new WorkReviewId(Guid.NewGuid()), review.WorkItemId, review.ExecutionId,
            review.ExecutorId, review.ReviewerId, review.IsSelfReview, review.ExecutionOutcome, review.Verdict,
            review.CriterionResults, review.Cause, review.Recommendation, review.RecoveryDecision, review.RecoveryReason,
            1, review.ReviewedAt).Value!;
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
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, true)], context))).IsFailure);
    }

    [Fact]
    public async Task Review_RejectsUnknownReviewerWrongItemAndStaleExecution_WithoutAudit()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, criterion) = await Seed(sp);
        var (other, _, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, true)], Provisioning))).IsFailure);
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(other, execution, [], context))).IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, false)], context))).IsSuccess);
        await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
        before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, true)], context))).IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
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
        var execution = await Execute(bus, item, context, WorkExecutionOutcome.Failed);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewId>(
            new(item, execution, WorkRecoveryDecision.Decompose, "Cause", "Recommendation", null, context))).IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(WorkItemStatus.AwaitingReview, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!.Status);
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
        var decomposition = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
            new(parent, [new(new WorkItemId(Guid.NewGuid()), parent, "Child", "Description", WorkItemKind.General, [], [])], context));
        Assert.True(decomposition.IsSuccess, decomposition.Error?.ToString());
        var child = Assert.Single(decomposition.Value!);
        if (cancelChild)
            Assert.True((await bus.SendAsync<CancelWorkItemCommand, WorkItemId>(new(child, "Not required", context))).IsSuccess);
        var execution = await Execute(bus, parent, context, WorkExecutionOutcome.Succeeded);
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var approved = await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(parent, execution, [new(criterion, true)], context));
        Assert.Equal(cancelChild, approved.IsSuccess);
        if (!cancelChild)
        {
            Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
            Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
            Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
                new(parent, execution, [new(criterion, false)], context))).IsSuccess);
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
        WorkItemChildSpecification[] specs =
        [
            new(one, parent, "First", "Description", WorkItemKind.General, [], []),
            new(two, parent, "Second", "Description", WorkItemKind.General, [one], []),
            new(three, one, "Nested", "Description", WorkItemKind.General, [], [])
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
                await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(new(parent, specs, context)));
            Assert.Equal(before, await audit.ReadAllAsync());
            Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
            Assert.Equal(3, (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(parent)).Value!.Version);
            Sql("DROP TRIGGER injected_decomposition_failure");
        }
        var result = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(new(parent, specs, context));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        var ids = result.Value!;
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
        Assert.Equal(WorkItemStatus.Backlog, nested.Status);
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
        var children = await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
            new(parent, [new(new WorkItemId(Guid.NewGuid()), parent, "Child", "Description", WorkItemKind.General, [], [])], context));
        Assert.True(children.IsSuccess);
        var child = Assert.Single(children.Value!);
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(new(child, [otherRoot], context))).IsSuccess);
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(new(otherRoot, [parent], context))).IsFailure);
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(new(child, [], context))).IsSuccess);
        Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(new(parent, [child], context))).IsSuccess);
        Assert.True((await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(new(parent, null, null, context))).IsFailure);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemId>(new(child, context))).IsSuccess);
        var childExecution = await Execute(bus, child, context, WorkExecutionOutcome.Succeeded);
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(new(child, childExecution, [], context))).IsSuccess);
        var execution = await Execute(bus, parent, context, WorkExecutionOutcome.Succeeded);
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(new(parent, execution, [new(criterion, true)], context))).IsSuccess);
    }

    [Fact]
    public async Task Review_LoadsDeactivatedReviewerFromStore_AndRejectsWithoutWrites()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, criterion) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await Execute(bus, item, context, WorkExecutionOutcome.Succeeded);
        var actors = sp.GetRequiredService<IStore<WorkActor, WorkActorId>>();
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var loaded = (await actors.LoadAsync(actor, ct)).Value!;
            Assert.True(loaded.Deactivate(context).IsSuccess);
            return await actors.SaveAsync(loaded, ct);
        })).IsSuccess);
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, true)], context))).IsFailure);
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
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
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            (item, actor, criterion) = await Seed(scope.ServiceProvider);
            execution = await Execute(scope.ServiceProvider.GetRequiredService<ICommandBus>(), item,
                Provisioning with { ActorId = actor }, WorkExecutionOutcome.Succeeded);
            var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            Assert.True((await bus.SendAsync<CreateAgentProfileCommand, AgentProfileId>(
                new("Profile", "Provider", "Model", Provisioning))).IsSuccess);
            var (dependent, _, _) = await Seed(scope.ServiceProvider);
            Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(
                new(dependent, [item], Provisioning with { ActorId = actor }))).IsSuccess);
            itemRows = (string?)Sql("SELECT group_concat(payload) FROM work_items");
            executionRows = (string?)Sql("SELECT group_concat(payload) FROM work_executions");
            actorRows = (string?)Sql("SELECT group_concat(payload) FROM work_actors");
            auditRows = (string?)Sql("SELECT group_concat(payload) FROM audit_entries");
            profileRows = (string?)Sql("SELECT group_concat(payload) FROM agent_profiles");
            dependencyRows = (string?)Sql("SELECT group_concat(work_item_id || ':' || dependency_id) FROM work_item_dependencies");
        }
        Sql("DROP TABLE work_reviews; PRAGMA user_version = 2");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        var sp = scope2.ServiceProvider;
        sp.GetRequiredService<IUnitOfWork>();
        Assert.Equal(3L, Sql("PRAGMA user_version"));
        Assert.Equal(itemRows, Sql("SELECT group_concat(payload) FROM work_items"));
        Assert.Equal(executionRows, Sql("SELECT group_concat(payload) FROM work_executions"));
        Assert.Equal(actorRows, Sql("SELECT group_concat(payload) FROM work_actors"));
        Assert.Equal(auditRows, Sql("SELECT group_concat(payload) FROM audit_entries"));
        Assert.Equal(profileRows, Sql("SELECT group_concat(payload) FROM agent_profiles"));
        Assert.Equal(dependencyRows, Sql("SELECT group_concat(work_item_id || ':' || dependency_id) FROM work_item_dependencies"));
        Assert.True((await sp.GetRequiredService<ICommandBus>().SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(item, execution, [new(criterion, true)], Provisioning with { ActorId = actor }))).IsSuccess);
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
    [InlineData(WorkExecutionOutcome.Failed)]
    [InlineData(WorkExecutionOutcome.Abandoned)]
    [InlineData(WorkExecutionOutcome.Succeeded)]
    public async Task Decomposition_RejectsActiveExecutionAndEveryPendingOutcome(WorkExecutionOutcome? outcome)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, _) = await Seed(sp);
        var context = Provisioning with { ActorId = actor };
        var bus = sp.GetRequiredService<ICommandBus>();
        var execution = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(new(parent, null, null, context));
        Assert.True(execution.IsSuccess);
        if (outcome.HasValue)
            Assert.True((await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionId>(
                new(parent, execution.Value, outcome.Value, "Summary", context))).IsSuccess);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        Assert.True((await bus.SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
            new(parent, [new(new WorkItemId(Guid.NewGuid()), parent, "Child", "Description", WorkItemKind.General, [], [])], context))).IsFailure);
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
        Assert.True((await sp.GetRequiredService<ICommandBus>().SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
            new(parent, [new(new WorkItemId(Guid.NewGuid()), other, "Child", "Description", WorkItemKind.General, [], [])], context))).IsFailure);
        var forged = WorkItem.New(new WorkItemId(Guid.NewGuid()), new WorkItemId(Guid.NewGuid()),
            "Child", "Description", 1, WorkItemStatus.Backlog, WorkItemKind.General, [], [],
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
        var result = await sp.GetRequiredService<ICommandBus>().SendAsync<DecomposeWorkItemCommand, WorkItemId[]>(
            new(parent, [new(new WorkItemId(Guid.NewGuid()), parent, "Child", "Description", WorkItemKind.General, [], [])], context));
        Assert.True(result.IsSuccess);
        var child = Assert.Single(result.Value!);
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

    private static async Task<(WorkItemId, WorkActorId, VerificationCriterionId)> Seed(IServiceProvider sp)
    {
        var bus = sp.GetRequiredService<ICommandBus>();
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorId>(new("Human", null, Provisioning));
        Assert.True(actor.IsSuccess);
        var context = Provisioning with { ActorId = actor.Value };
        var item = await bus.SendAsync<CreateWorkItemCommand, WorkItemId>(new("Title", "Description", WorkItemKind.General, context));
        Assert.True(item.IsSuccess);
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = "Criterion",
            VerificationMethod = VerificationMethod.Manual
        };
        Assert.True((await bus.SendAsync<SetWorkItemVerificationCriteriaCommand, WorkItemId>(
            new(item.Value, [criterion], context))).IsSuccess);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemId>(new(item.Value, context))).IsSuccess);
        return (item.Value, actor.Value, criterion.Id);
    }

    private static async Task<WorkExecutionId> Execute(ICommandBus bus, WorkItemId item, MutationContext context, WorkExecutionOutcome outcome)
    {
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(new(item, null, null, context));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionId>(new(item, started.Value, outcome, "Summary", context));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        return started.Value;
    }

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
