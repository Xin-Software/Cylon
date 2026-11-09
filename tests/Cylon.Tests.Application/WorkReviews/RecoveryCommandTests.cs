using System.Text.Json;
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

public sealed class RecoveryCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly MutationContext Provisioning = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 1, 0, 0, TimeSpan.Zero));
    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(WorkExecutionOutcome.Failed, true)]
    [InlineData(WorkExecutionOutcome.Abandoned, false)]
    public async Task Recovery_ReopensExactReviewChildrenDependenciesAndAudit_ThenGatesRetry(
        WorkExecutionOutcome outcome, bool selfReview)
    {
        WorkItemId parentId;
        WorkExecutionId failedExecutionId;
        WorkReviewId reviewId;
        WorkActorId executorId;
        WorkActorId reviewerId;
        WorkItemId[] childIds;
        VerificationCriterion criterion;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var (parent, executor, failedExecution, parentCriterion) = await Seed(sp, outcome);
            parentId = parent;
            executorId = executor;
            failedExecutionId = failedExecution;
            criterion = parentCriterion;
            var bus = sp.GetRequiredService<ICommandBus>();
            reviewerId = selfReview ? executor
                : (await bus.SendAsync<CreateWorkActorCommand, WorkActorId>(new("Reviewer", null, Provisioning))).Value;
            var context = Provisioning with { ActorId = reviewerId, Now = Provisioning.Now.AddMinutes(1) };
            var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
            var references = Children(parent);
            var result = await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(
                new(parent, failedExecution, "Exact cause", "Exact recommendation", "Exact reason", true, references, context));
            Assert.True(result.IsSuccess, result.Error?.ToString());
            reviewId = result.Value;
            var review = (await sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>().LoadAsync(reviewId)).Value!;
            childIds = review.RecoveryChildIds;
            Assert.Equal(2, childIds.Length);
            Assert.DoesNotContain(references[0].Id, childIds);
            Assert.DoesNotContain(references[1].Id, childIds);
            var events = (await sp.GetRequiredService<IAuditLog>().ReadAllAsync()).Skip(before.Count).ToArray();
            Assert.Equal(
                [typeof(WorkReviewRecorded).FullName, typeof(WorkItemReviewRecorded).FullName,
                    typeof(WorkItemDecomposed).FullName, typeof(WorkItemCreated).FullName,
                    typeof(WorkItemCreated).FullName, typeof(WorkItemDependenciesChanged).FullName],
                events.Select(entry => entry.EventType));
            Assert.Equal([reviewId.Value, parent.Value, parent.Value, childIds[0].Value, childIds[1].Value, parent.Value],
                events.Select(entry => entry.AggregateId));
            Assert.Equal([1, 6, 6, 1, 1, 6], events.Select(entry => entry.AggregateVersion));
            Assert.All(events, entry => Assert.Equal(context.ActorId, entry.ActorId));
            Assert.All(events, entry => Assert.Equal(context.Now, entry.OccurredAtUtc));
            using var reviewPayload = JsonDocument.Parse(events[0].SerializedPayload);
            Assert.Equal("Exact cause", reviewPayload.RootElement.GetProperty("Cause").GetString());
            Assert.Equal("Exact recommendation", reviewPayload.RootElement.GetProperty("Recommendation").GetString());
            Assert.Equal("Exact reason", reviewPayload.RootElement.GetProperty("RecoveryReason").GetString());
            Assert.Equal(selfReview, reviewPayload.RootElement.GetProperty("IsSelfReview").GetBoolean());
            Assert.Equal(2, reviewPayload.RootElement.GetProperty("RecoveryChildIds").GetArrayLength());
            Assert.Equal(childIds[0].Value, reviewPayload.RootElement.GetProperty("RecoveryChildIds")[0].GetProperty("Value").GetGuid());
            using var decompositionPayload = JsonDocument.Parse(events[2].SerializedPayload);
            Assert.Equal("Recover first", decompositionPayload.RootElement.GetProperty("Children")[0].GetProperty("Title").GetString());
            Assert.Equal(parent.Value, decompositionPayload.RootElement.GetProperty("Children")[0].GetProperty("ParentId").GetProperty("Value").GetGuid());
            using var dependencyPayload = JsonDocument.Parse(events[^1].SerializedPayload);
            Assert.Equal(0, dependencyPayload.RootElement.GetProperty("OldDependencies").GetArrayLength());
            Assert.Equal(2, dependencyPayload.RootElement.GetProperty("NewDependencies").GetArrayLength());
            var exposedIds = review.RecoveryChildIds;
            exposedIds[0] = new WorkItemId(Guid.NewGuid());
            Assert.Equal(childIds, review.RecoveryChildIds);
        }

        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var services = reopenedScope.ServiceProvider;
        var reviews = services.GetRequiredService<IStore<WorkReview, WorkReviewId>>();
        var durableReview = (await reviews.LoadAsync(reviewId)).Value!;
        Assert.Equal(childIds, durableReview.RecoveryChildIds);
        Assert.Equal(failedExecutionId, durableReview.ExecutionId);
        Assert.Equal(executorId, durableReview.ExecutorId);
        Assert.Equal(reviewerId, durableReview.ReviewerId);
        Assert.Equal(selfReview, durableReview.IsSelfReview);
        Assert.Equal(outcome, durableReview.ExecutionOutcome);
        Assert.Equal(WorkRecoveryDecision.Decompose, durableReview.RecoveryDecision);
        Assert.Equal("Exact cause", durableReview.Cause);
        Assert.Equal("Exact recommendation", durableReview.Recommendation);
        Assert.Equal("Exact reason", durableReview.RecoveryReason);
        Assert.Null(durableReview.CriterionResults.Single().Passed);
        Assert.Equal(criterion.Description, durableReview.CriterionResults.Single().Description);
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var parentAfter = (await items.LoadAsync(parentId)).Value!;
        Assert.Equal(WorkItemStatus.Ready, parentAfter.Status);
        Assert.Null(parentAfter.CurrentExecutionId);
        Assert.Equal(1, parentAfter.AttemptCount);
        Assert.Equal(childIds, parentAfter.Dependencies);
        Assert.Equal(6, parentAfter.Version);
        Assert.Equal([childIds[0]], (await items.LoadAsync(childIds[1])).Value!.Dependencies);
        Assert.Equal(parentId, (await items.LoadAsync(childIds[0])).Value!.ParentId);
        var retryContext = Provisioning with { ActorId = executorId, Now = Provisioning.Now.AddMinutes(2) };
        var commandBus = services.GetRequiredService<ICommandBus>();
        var audit = services.GetRequiredService<IAuditLog>();
        var beforeRetry = await audit.ReadAllAsync();
        Assert.True((await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(
            new(parentId, null, null, retryContext))).IsFailure);
        Assert.Equal(beforeRetry, await audit.ReadAllAsync());
        foreach (var childId in childIds)
        {
            Assert.True((await commandBus.SendAsync<MarkWorkItemReadyCommand, WorkItemId>(new(childId, retryContext))).IsSuccess);
            var execution = await Execute(commandBus, childId, retryContext, WorkExecutionOutcome.Succeeded);
            Assert.True((await commandBus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
                new(childId, execution, [], retryContext))).IsSuccess);
            if (childId == childIds[0])
                Assert.True((await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(
                    new(parentId, null, null, retryContext))).IsFailure);
        }
        var retry = await Execute(commandBus, parentId, retryContext, WorkExecutionOutcome.Succeeded);
        Assert.True((await commandBus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(parentId, retry, [new(criterion.Id, true)], retryContext))).IsSuccess);
        Assert.Equal(WorkItemStatus.Done, (await items.LoadAsync(parentId)).Value!.Status);
        Assert.Equal(2, (await items.LoadAsync(parentId)).Value!.AttemptCount);
        Assert.Equal(childIds, (await reviews.LoadAsync(reviewId)).Value!.RecoveryChildIds);
        Assert.Equal(3L, Sql("PRAGMA user_version"));
    }

    [Theory]
    [InlineData("parent-save", WorkExecutionOutcome.Failed)]
    [InlineData("audit-append", WorkExecutionOutcome.Abandoned)]
    [InlineData("later-handler", WorkExecutionOutcome.Failed)]
    public async Task RecoveryFailure_AfterChildInsertsOrAudit_RollsBackEntireTransactionAndAllowsRetry(
        string failureStage, WorkExecutionOutcome outcome)
    {
        using var provider = Provider(services =>
        {
            services.AddScoped<FailureState>();
            services.AddKeyedScoped<IEventHandler, LaterFailureHandler>(typeof(Event));
        });
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, execution, _) = await Seed(sp, outcome);
        var context = Provisioning with { ActorId = actor, Now = Provisioning.Now.AddMinutes(1) };
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        var itemBefore = (string?)Sql("SELECT payload FROM work_items");
        var executionBefore = (string?)Sql("SELECT payload FROM work_executions");
        if (failureStage == "parent-save")
            Sql("""
                CREATE TRIGGER injected_recovery_failure BEFORE UPDATE ON work_items
                WHEN (SELECT COUNT(*) FROM work_items) = 3
                BEGIN SELECT RAISE(ABORT, 'Injected failure after child inserts'); END;
                """);
        else if (failureStage == "audit-append")
            Sql("""
                CREATE TRIGGER injected_recovery_failure BEFORE INSERT ON audit_entries
                WHEN NEW.event_type LIKE '%WorkItemDependenciesChanged'
                    AND (SELECT COUNT(*) FROM work_reviews) = 1
                    AND (SELECT COUNT(*) FROM audit_entries WHERE event_type LIKE '%WorkItemDecomposed') = 1
                    AND (SELECT COUNT(*) FROM audit_entries WHERE event_type LIKE '%WorkItemCreated') = 3
                BEGIN SELECT RAISE(ABORT, 'Injected failure after review and child audit'); END;
                """);
        var failure = sp.GetRequiredService<FailureState>();
        failure.Enabled = failureStage == "later-handler";
        var command = new RecordFailedWorkReviewAndDecomposeCommand(
            parent, execution, "Cause", "Recommendation", "Reason", true, Children(parent), context);
        var bus = sp.GetRequiredService<ICommandBus>();
        if (failureStage == "later-handler")
        {
            Assert.True((await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(command)).IsFailure);
            Assert.Equal(6, failure.RecoveryEvents);
        }
        else
        {
            var error = await Assert.ThrowsAsync<SqliteException>(async () =>
                await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(command));
            Assert.Contains("Injected failure after", error.Message);
        }
        Assert.Equal(itemBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(executionBefore, Sql("SELECT payload FROM work_executions"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await audit.ReadAllAsync());
        var pending = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(parent)).Value!;
        Assert.Equal(WorkItemStatus.AwaitingReview, pending.Status);
        Assert.Equal(execution, pending.CurrentExecutionId);
        failure.Enabled = false;
        if (failureStage != "later-handler")
            Sql("DROP TRIGGER injected_recovery_failure");
        Assert.True((await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(command)).IsSuccess);
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(before.Count + 6, (await audit.ReadAllAsync()).Count);
    }

    [Theory]
    [InlineData("blank-title")]
    [InlineData("blank-criterion")]
    [InlineData("unknown-dependency")]
    [InlineData("parent-dependency")]
    [InlineData("sibling-cycle")]
    [InlineData("nested-parent")]
    [InlineData("duplicate-reference")]
    [InlineData("unclear")]
    [InlineData("blank-reason")]
    public async Task InvalidRecovery_LeavesItemExecutionChildrenReviewAndAuditUnchanged(string invalid)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, execution, _) = await Seed(sp, WorkExecutionOutcome.Failed);
        var children = Children(parent);
        children = invalid switch
        {
            "blank-title" => [children[0] with { Title = " " }, children[1]],
            "blank-criterion" => [children[0] with
            {
                VerificationCriteria = [new VerificationCriterion
                {
                    Id = new VerificationCriterionId(Guid.NewGuid()), Description = " ",
                    VerificationMethod = VerificationMethod.Manual
                }]
            }, children[1]],
            "unknown-dependency" => [children[0] with { Dependencies = [new WorkItemId(Guid.NewGuid())] }, children[1]],
            "parent-dependency" => [children[0] with { Dependencies = [parent] }, children[1]],
            "sibling-cycle" => [children[0] with { Dependencies = [children[1].Id] }, children[1]],
            "nested-parent" => [children[0], children[1] with { ParentId = children[0].Id }],
            "duplicate-reference" => [children[0], children[1] with { Id = children[0].Id }],
            _ => children
        };
        var itemBefore = (string?)Sql("SELECT payload FROM work_items");
        var executionBefore = (string?)Sql("SELECT payload FROM work_executions");
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        var result = await sp.GetRequiredService<ICommandBus>().SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(
            new(parent, execution, "Cause", "Recommendation", invalid == "blank-reason" ? " " : "Reason",
                invalid != "unclear", children, Provisioning with { ActorId = actor }));
        Assert.True(result.IsFailure);
        Assert.Equal(itemBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(executionBefore, Sql("SELECT payload FROM work_executions"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(before, await audit.ReadAllAsync());
    }

    [Theory]
    [InlineData("unknown-reviewer")]
    [InlineData("inactive-reviewer")]
    [InlineData("wrong-item")]
    [InlineData("wrong-execution")]
    [InlineData("succeeded")]
    public async Task Recovery_UsesExactCurrentExecutionAndAuthoritativeActiveReviewer(string invalid)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, execution, _) = await Seed(sp,
            invalid == "succeeded" ? WorkExecutionOutcome.Succeeded : WorkExecutionOutcome.Abandoned);
        var context = Provisioning with { ActorId = actor };
        if (invalid == "unknown-reviewer")
            context = Provisioning;
        else if (invalid == "inactive-reviewer")
        {
            var actors = sp.GetRequiredService<IStore<WorkActor, WorkActorId>>();
            Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
            {
                var loaded = (await actors.LoadAsync(actor, ct)).Value!;
                Assert.True(loaded.Deactivate(context).IsSuccess);
                return await actors.SaveAsync(loaded, ct);
            })).IsSuccess);
        }
        else if (invalid == "wrong-item")
        {
            var other = await sp.GetRequiredService<ICommandBus>().SendAsync<CreateWorkItemCommand, WorkItemId>(
                new("Other", "Description", WorkItemKind.General, context));
            parent = other.Value;
        }
        else if (invalid == "wrong-execution")
            execution = new WorkExecutionId(Guid.NewGuid());
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var itemRows = Sql("SELECT group_concat(payload) FROM work_items");
        Assert.True((await sp.GetRequiredService<ICommandBus>().SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(
            new(parent, execution, "Cause", "Recommendation", "Reason", true, Children(parent), context))).IsFailure);
        Assert.Equal(itemRows, Sql("SELECT group_concat(payload) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Fact]
    public async Task LegacyReviewPayloadWithoutRecoveryChildIds_HydratesEmptyOnlyForNonDecompose()
    {
        WorkReviewId legacyId;
        WorkReviewId malformedId;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var (item, actor, executionId, _) = await Seed(sp, WorkExecutionOutcome.Failed);
            var criterion = new WorkReviewCriterionResult(
                new VerificationCriterionId(Guid.NewGuid()), "Legacy criterion", VerificationMethod.Manual, null, null);
            var review = WorkReview.New(new WorkReviewId(Guid.NewGuid()), item, executionId, actor, actor, true,
                WorkExecutionOutcome.Failed, WorkReviewVerdict.Failed, [criterion], "Legacy cause",
                "Legacy recommendation", WorkRecoveryDecision.Retry, null, 1, Provisioning.Now).Value!;
            legacyId = review.Id;
            var payload = JsonSerializer.SerializeToNode(review)!;
            payload.AsObject().Remove("RecoveryChildIds");
            InsertReview(review, payload.ToJsonString());
            var (other, otherActor, otherExecution, _) = await Seed(sp, WorkExecutionOutcome.Abandoned);
            var malformed = WorkReview.New(new WorkReviewId(Guid.NewGuid()), other, otherExecution, otherActor,
                otherActor, true, WorkExecutionOutcome.Abandoned, WorkReviewVerdict.Failed, [],
                "Cause", "Recommendation", WorkRecoveryDecision.Decompose, "Reason", 1, Provisioning.Now,
                [new WorkItemId(Guid.NewGuid())]).Value!;
            malformedId = malformed.Id;
            payload = JsonSerializer.SerializeToNode(malformed)!;
            payload.AsObject().Remove("RecoveryChildIds");
            InsertReview(malformed, payload.ToJsonString());
        }
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var reviews = reopenedScope.ServiceProvider.GetRequiredService<IStore<WorkReview, WorkReviewId>>();
        var legacy = (await reviews.LoadAsync(legacyId)).Value!;
        Assert.Empty(legacy.RecoveryChildIds);
        Assert.Equal("Legacy cause", legacy.Cause);
        Assert.Equal(WorkRecoveryDecision.Retry, legacy.RecoveryDecision);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reviews.LoadAsync(malformedId));
        Assert.Equal(3L, Sql("PRAGMA user_version"));
    }

    [Fact]
    public async Task Recovery_PreservesExistingCrossTreePrerequisites_AndAuditsExactDependencyChange()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var bus = sp.GetRequiredService<ICommandBus>();
        var (prerequisite, actor, priorExecution, criterion) = await Seed(sp, WorkExecutionOutcome.Succeeded);
        var context = Provisioning with { ActorId = actor };
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewId>(
            new(prerequisite, priorExecution, [new(criterion.Id, true)], context))).IsSuccess);
        var (parent, executor, failedExecution, _) = await Seed(sp, WorkExecutionOutcome.Failed, [prerequisite]);
        context = Provisioning with { ActorId = executor };
        var children = Children(parent);
        children[0] = children[0] with { Dependencies = [prerequisite] };
        var recovery = await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewId>(
            new(parent, failedExecution, "Cause", "Recommendation", "Reason", true, children, context));
        Assert.True(recovery.IsSuccess, recovery.Error?.ToString());
        var review = (await sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>().LoadAsync(recovery.Value)).Value!;
        var items = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var updatedParent = (await items.LoadAsync(parent)).Value!;
        Assert.Equal([prerequisite, .. review.RecoveryChildIds], updatedParent.Dependencies);
        Assert.Equal([prerequisite], (await items.LoadAsync(review.RecoveryChildIds[0])).Value!.Dependencies);
        var entry = (await sp.GetRequiredService<IAuditLog>().ReadAsync(parent.Value)).Last();
        Assert.Equal(typeof(WorkItemDependenciesChanged).FullName, entry.EventType);
        using var payload = JsonDocument.Parse(entry.SerializedPayload);
        var oldDependencies = payload.RootElement.GetProperty("OldDependencies");
        Assert.Equal(1, oldDependencies.GetArrayLength());
        Assert.Equal(prerequisite.Value, oldDependencies[0].GetProperty("Value").GetGuid());
        var newDependencies = payload.RootElement.GetProperty("NewDependencies");
        Assert.Equal(3, newDependencies.GetArrayLength());
        Assert.Equal(prerequisite.Value, newDependencies[0].GetProperty("Value").GetGuid());
        Assert.Equal(review.RecoveryChildIds[0].Value, newDependencies[1].GetProperty("Value").GetGuid());
        Assert.Equal(review.RecoveryChildIds[1].Value, newDependencies[2].GetProperty("Value").GetGuid());
    }

    [Fact]
    public async Task RecoveryReviewStore_RejectsMissingChildrenWithoutItemOrAuditWrites()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, execution, _) = await Seed(sp, WorkExecutionOutcome.Failed);
        var review = WorkReview.New(new WorkReviewId(Guid.NewGuid()), parent, execution, actor, actor, true,
            WorkExecutionOutcome.Failed, WorkReviewVerdict.Failed, [], "Cause", "Recommendation",
            WorkRecoveryDecision.Decompose, "Reason", 1, Provisioning.Now, [new WorkItemId(Guid.NewGuid())]).Value!;
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var saved = await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct =>
            Task.FromResult(sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>().Add(review)));
        Assert.True(saved.IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    private void InsertReview(WorkReview review, string payload)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO work_reviews (id, version, work_item_id, execution_id, executor_id, reviewer_id, payload)
            VALUES ($id, 1, $item, $execution, $executor, $reviewer, $payload)
            """;
        command.Parameters.AddWithValue("$id", review.Id.Value.ToString());
        command.Parameters.AddWithValue("$item", review.WorkItemId.Value.ToString());
        command.Parameters.AddWithValue("$execution", review.ExecutionId.Value.ToString());
        command.Parameters.AddWithValue("$executor", review.ExecutorId.Value.ToString());
        command.Parameters.AddWithValue("$reviewer", review.ReviewerId.Value.ToString());
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
    }

    private sealed class FailureState
    {
        public bool Enabled { get; set; }
        public int RecoveryEvents { get; set; }
    }

    private sealed class LaterFailureHandler(FailureState state) : IEventHandler<Event>
    {
        public Task<Result<Unit>> HandleAsync(Event @event, CancellationToken cancellationToken = default)
        {
            if (state.Enabled)
            {
                state.RecoveryEvents++;
                if (@event is WorkItemDependenciesChanged)
                    return Task.FromResult(Error.Validation("Injected failure after child and review events.").ToFailureResult<Unit>());
            }
            return Task.FromResult(Result<Unit>.Success());
        }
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

    private static WorkItemChildSpecification[] Children(WorkItemId parent)
    {
        var one = new WorkItemId(Guid.NewGuid());
        return
        [
            new(one, parent, "Recover first", "First recovery description", WorkItemKind.General, [], []),
            new(new WorkItemId(Guid.NewGuid()), parent, "Recover second", "Second recovery description", WorkItemKind.General, [one], [])
        ];
    }

    private static async Task<(WorkItemId, WorkActorId, WorkExecutionId, VerificationCriterion)> Seed(
        IServiceProvider sp, WorkExecutionOutcome outcome, WorkItemId[]? dependencies = null)
    {
        var bus = sp.GetRequiredService<ICommandBus>();
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorId>(new("Executor", null, Provisioning));
        Assert.True(actor.IsSuccess);
        var context = Provisioning with { ActorId = actor.Value };
        var item = await bus.SendAsync<CreateWorkItemCommand, WorkItemId>(new("Parent", "Parent description", WorkItemKind.General, context));
        Assert.True(item.IsSuccess);
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = "Check parent result",
            VerificationMethod = VerificationMethod.Manual,
            VerificationHint = "Keep exact hint"
        };
        Assert.True((await bus.SendAsync<SetWorkItemVerificationCriteriaCommand, WorkItemId>(
            new(item.Value, [criterion], context))).IsSuccess);
        if (dependencies is not null)
            Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemId>(new(item.Value, dependencies, context))).IsSuccess);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemId>(new(item.Value, context))).IsSuccess);
        var execution = await Execute(bus, item.Value, context, outcome);
        return (item.Value, actor.Value, execution, criterion);
    }

    private static async Task<WorkExecutionId> Execute(ICommandBus bus, WorkItemId item, MutationContext context, WorkExecutionOutcome outcome)
    {
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionId>(new(item, null, null, context));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionId>(
            new(item, started.Value, outcome, "Execution summary", context));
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
}
