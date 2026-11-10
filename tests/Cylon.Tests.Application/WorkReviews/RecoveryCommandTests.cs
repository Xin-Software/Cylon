using System.Text.Json;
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
using CompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using ContractRecoveryDecision = Cylon.Application.Contracts.WorkReviews.WorkRecoveryDecision;
using CreateWorkActorCommand = Cylon.Application.Contracts.WorkActors.CreateWorkActorCommand;
using CreateWorkItemCommand = Cylon.Application.Contracts.WorkItems.CreateWorkItemCommand;
using DomainMutationContext = Cylon.Domain.MutationContext;
using DomainRecoveryDecision = Cylon.Domain.WorkReviews.WorkRecoveryDecision;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;
using DomainWorkItemChildSpecification = Cylon.Domain.WorkItems.WorkItemChildSpecification;
using DomainWorkItemKind = Cylon.Domain.WorkItems.WorkItemKind;
using DomainWorkItemStatus = Cylon.Domain.WorkItems.WorkItemStatus;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;
using ContractWorkItemChildSpecification = Cylon.Application.Contracts.WorkItems.WorkItemChildSpecification;
using ContractReviewCriterionInput = Cylon.Application.Contracts.WorkReviews.WorkReviewCriterionInput;
using WorkItemIdsResponse = Cylon.Application.Contracts.WorkItems.WorkItemIdsResponse;
using MarkWorkItemReadyCommand = Cylon.Application.Contracts.WorkItems.MarkWorkItemReadyCommand;
using RecordFailedWorkReviewAndDecomposeCommand =
    Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewAndDecomposeCommand;
using RecordFailedWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewCommand;
using RecordSuccessfulWorkReviewCommand = Cylon.Application.Contracts.WorkReviews.RecordSuccessfulWorkReviewCommand;
using SetWorkItemDependenciesCommand = Cylon.Application.Contracts.WorkItems.SetWorkItemDependenciesCommand;
using SetWorkItemVerificationCriteriaCommand = Cylon.Application.Contracts.WorkItems.SetWorkItemVerificationCriteriaCommand;
using StartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;
using WorkActorIdResponse = Cylon.Application.Contracts.WorkActors.WorkActorIdResponse;
using WorkExecutionIdResponse = Cylon.Application.Contracts.WorkExecutions.WorkExecutionIdResponse;
using WorkItemIdResponse = Cylon.Application.Contracts.WorkItems.WorkItemIdResponse;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;

namespace Cylon.Tests.Application.WorkReviews;

public sealed class RecoveryCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly DomainMutationContext Provisioning = new(new WorkActorId(Guid.NewGuid()),
        new DateTimeOffset(2026, 11, 9, 1, 0, 0, TimeSpan.Zero));
    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(DomainWorkExecutionOutcome.Failed, true)]
    [InlineData(DomainWorkExecutionOutcome.Abandoned, false)]
    public async Task Recovery_ReopensExactReviewChildrenDependenciesAndAudit_ThenGatesRetry(
        DomainWorkExecutionOutcome outcome, bool selfReview)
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
            if (selfReview)
                reviewerId = executor;
            else
            {
                var reviewer = await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
                    new("Reviewer", null, ContractContext(Provisioning)));
                Assert.True(reviewer.IsSuccessGetValue(out var reviewerResponse), reviewer.Error?.ToString());
                reviewerId = new WorkActorId(reviewerResponse.Id);
            }
            var context = Provisioning with { ActorId = reviewerId, Now = Provisioning.Now.AddMinutes(1) };
            var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
            var references = Children(parent);
            var result = await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
                new(parent.Value, failedExecution.Value, "Exact cause", "Exact recommendation", "Exact reason", true,
                    ContractChildren(references), ContractContext(context)));
            Assert.True(result.IsSuccessGetValue(out var reviewResponse), result.Error?.ToString());
            reviewId = new WorkReviewId(reviewResponse.Id);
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
        Assert.Equal(DomainRecoveryDecision.Decompose, durableReview.RecoveryDecision);
        Assert.Equal("Exact cause", durableReview.Cause);
        Assert.Equal("Exact recommendation", durableReview.Recommendation);
        Assert.Equal("Exact reason", durableReview.RecoveryReason);
        Assert.Null(durableReview.CriterionResults.Single().Passed);
        Assert.Equal(criterion.Description, durableReview.CriterionResults.Single().Description);
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var parentAfter = (await items.LoadAsync(parentId)).Value!;
        Assert.Equal(DomainWorkItemStatus.Ready, parentAfter.Status);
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
        Assert.True((await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(parentId.Value, null, null, ContractContext(retryContext)))).IsFailure);
        Assert.Equal(beforeRetry, await audit.ReadAllAsync());
        foreach (var childId in childIds)
        {
            Assert.True((await commandBus.SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(
                new(childId.Value, ContractContext(retryContext)))).IsSuccess);
            var execution = await Execute(commandBus, childId, retryContext, DomainWorkExecutionOutcome.Succeeded);
            Assert.True((await commandBus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(childId.Value, execution.Value, [], ContractContext(retryContext)))).IsSuccess);
            if (childId == childIds[0])
                Assert.True((await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                    new(parentId.Value, null, null, ContractContext(retryContext)))).IsFailure);
        }
        var retry = await Execute(commandBus, parentId, retryContext, DomainWorkExecutionOutcome.Succeeded);
        Assert.True((await commandBus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(parentId.Value, retry.Value, [new ContractReviewCriterionInput(criterion.Id.Value, true)],
                ContractContext(retryContext)))).IsSuccess);
        Assert.Equal(DomainWorkItemStatus.Done, (await items.LoadAsync(parentId)).Value!.Status);
        Assert.Equal(2, (await items.LoadAsync(parentId)).Value!.AttemptCount);
        Assert.Equal(childIds, (await reviews.LoadAsync(reviewId)).Value!.RecoveryChildIds);
        Assert.Equal(8L, Sql("PRAGMA user_version"));
    }

    [Theory]
    [InlineData("parent-save", DomainWorkExecutionOutcome.Failed)]
    [InlineData("audit-append", DomainWorkExecutionOutcome.Abandoned)]
    [InlineData("later-handler", DomainWorkExecutionOutcome.Failed)]
    public async Task RecoveryFailure_AfterChildInsertsOrAudit_RollsBackEntireTransactionAndAllowsRetry(
        string failureStage, DomainWorkExecutionOutcome outcome)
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
            parent.Value, execution.Value, "Cause", "Recommendation", "Reason", true,
            ContractChildren(Children(parent)), ContractContext(context));
        var bus = sp.GetRequiredService<ICommandBus>();
        if (failureStage == "later-handler")
        {
            Assert.True((await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(command)).IsFailure);
            Assert.Equal(6, failure.RecoveryEvents);
        }
        else
        {
            var error = await Assert.ThrowsAsync<SqliteException>(async () =>
                await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(command));
            Assert.Contains("Injected failure after", error.Message);
        }
        Assert.Equal(itemBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(executionBefore, Sql("SELECT payload FROM work_executions"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(before, await audit.ReadAllAsync());
        var pending = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(parent)).Value!;
        Assert.Equal(DomainWorkItemStatus.AwaitingReview, pending.Status);
        Assert.Equal(execution, pending.CurrentExecutionId);
        failure.Enabled = false;
        if (failureStage != "later-handler")
            Sql("DROP TRIGGER injected_recovery_failure");
        Assert.True((await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(command)).IsSuccess);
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
        var (parent, actor, execution, _) = await Seed(sp, DomainWorkExecutionOutcome.Failed);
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
        var result = await sp.GetRequiredService<ICommandBus>()
            .SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
                new(parent.Value, execution.Value, "Cause", "Recommendation", invalid == "blank-reason" ? " " : "Reason",
                    invalid != "unclear", ContractChildren(children), ContractContext(Provisioning with { ActorId = actor })));
        Assert.True(result.IsFailure);
        Assert.Equal(itemBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(executionBefore, Sql("SELECT payload FROM work_executions"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_item_dependencies"));
        Assert.Equal(before, await audit.ReadAllAsync());
    }

    [Theory]
    [InlineData("null-child")]
    [InlineData("null-dependencies")]
    [InlineData("null-criteria")]
    [InlineData("null-criterion")]
    [InlineData("empty-dependency")]
    [InlineData("invalid-kind")]
    public async Task MalformedContractChildren_FailWithoutPartialWrites(string invalid)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (parent, actor, execution, _) = await Seed(sp, DomainWorkExecutionOutcome.Failed);
        var children = ContractChildren(Children(parent));
        children = invalid switch
        {
            "null-child" => [null!],
            "null-dependencies" => [children[0] with { Dependencies = null! }, children[1]],
            "null-criteria" => [children[0] with { VerificationCriteria = null! }, children[1]],
            "null-criterion" => [children[0] with { VerificationCriteria = [null!] }, children[1]],
            "empty-dependency" => [children[0] with { Dependencies = [Guid.Empty] }, children[1]],
            "invalid-kind" => [children[0] with { Kind = (Cylon.Application.Contracts.WorkItems.WorkItemKind)100 }, children[1]],
            _ => children
        };
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();

        var result = await sp.GetRequiredService<ICommandBus>()
            .SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
                new(parent.Value, execution.Value, "Cause", "Recommendation", "Reason", true, children,
                    ContractContext(Provisioning with { ActorId = actor })));

        Assert.True(result.IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_items"));
        Assert.Equal(before, await audit.ReadAllAsync());
    }

    [Fact]
    public async Task FailedReview_InvalidContractDecision_PreservesPendingReview()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var (item, actor, execution, _) = await Seed(sp, DomainWorkExecutionOutcome.Failed);
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();

        var result = await sp.GetRequiredService<ICommandBus>().SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
            new(item.Value, execution.Value, (ContractRecoveryDecision)100, "Cause", "Recommendation", "Reason",
                ContractContext(Provisioning with { ActorId = actor })));

        Assert.True(result.IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        var pending = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item)).Value!;
        Assert.Equal(DomainWorkItemStatus.AwaitingReview, pending.Status);
        Assert.Equal(execution, pending.CurrentExecutionId);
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
            invalid == "succeeded" ? DomainWorkExecutionOutcome.Succeeded : DomainWorkExecutionOutcome.Abandoned);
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
            var other = await sp.GetRequiredService<ICommandBus>().SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(
                new("Other", "Description", DomainWorkItemKind.General.ToContract(), ContractContext(context)));
            Assert.True(other.IsSuccessGetValue(out var otherResponse), other.Error?.ToString());
            parent = new WorkItemId(otherResponse.Id);
        }
        else if (invalid == "wrong-execution")
            execution = new WorkExecutionId(Guid.NewGuid());
        var before = await sp.GetRequiredService<IAuditLog>().ReadAllAsync();
        var itemRows = Sql("SELECT group_concat(payload) FROM work_items");
        Assert.True((await sp.GetRequiredService<ICommandBus>()
            .SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
                new(parent.Value, execution.Value, "Cause", "Recommendation", "Reason", true,
                    ContractChildren(Children(parent)), ContractContext(context)))).IsFailure);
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
            var (item, actor, executionId, _) = await Seed(sp, DomainWorkExecutionOutcome.Failed);
            var criterion = new WorkReviewCriterionResult(
                new VerificationCriterionId(Guid.NewGuid()), "Legacy criterion", VerificationMethod.Manual, null, null);
            var review = WorkReview.New(new WorkReviewId(Guid.NewGuid()), item, executionId, actor, actor, true,
                DomainWorkExecutionOutcome.Failed, WorkReviewVerdict.Failed, [criterion], "Legacy cause",
                "Legacy recommendation", DomainRecoveryDecision.Retry, null, 1, Provisioning.Now).Value!;
            legacyId = review.Id;
            var payload = JsonSerializer.SerializeToNode(review)!;
            payload.AsObject().Remove("RecoveryChildIds");
            InsertReview(review, payload.ToJsonString());
            var (other, otherActor, otherExecution, _) = await Seed(sp, DomainWorkExecutionOutcome.Abandoned);
            var malformed = WorkReview.New(new WorkReviewId(Guid.NewGuid()), other, otherExecution, otherActor,
                otherActor, true, DomainWorkExecutionOutcome.Abandoned, WorkReviewVerdict.Failed, [],
                "Cause", "Recommendation", DomainRecoveryDecision.Decompose, "Reason", 1, Provisioning.Now,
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
        Assert.Equal(DomainRecoveryDecision.Retry, legacy.RecoveryDecision);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await reviews.LoadAsync(malformedId));
        Assert.Equal(8L, Sql("PRAGMA user_version"));
    }

    [Fact]
    public async Task Recovery_PreservesExistingCrossTreePrerequisites_AndAuditsExactDependencyChange()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var bus = sp.GetRequiredService<ICommandBus>();
        var (prerequisite, actor, priorExecution, criterion) =
            await Seed(sp, DomainWorkExecutionOutcome.Succeeded);
        var context = Provisioning with { ActorId = actor };
        Assert.True((await bus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(prerequisite.Value, priorExecution.Value, [new ContractReviewCriterionInput(criterion.Id.Value, true)],
                ContractContext(context)))).IsSuccess);
        var (parent, executor, failedExecution, _) =
            await Seed(sp, DomainWorkExecutionOutcome.Failed, [prerequisite]);
        context = Provisioning with { ActorId = executor };
        var children = Children(parent);
        children[0] = children[0] with { Dependencies = [prerequisite] };
        var recovery = await bus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
            new(parent.Value, failedExecution.Value, "Cause", "Recommendation", "Reason", true,
                ContractChildren(children), ContractContext(context)));
        Assert.True(recovery.IsSuccessGetValue(out var recoveryResponse), recovery.Error?.ToString());
        var review = (await sp.GetRequiredService<IStore<WorkReview, WorkReviewId>>()
            .LoadAsync(new WorkReviewId(recoveryResponse.Id))).Value!;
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
        var (parent, actor, execution, _) = await Seed(sp, DomainWorkExecutionOutcome.Failed);
        var review = WorkReview.New(new WorkReviewId(Guid.NewGuid()), parent, execution, actor, actor, true,
            DomainWorkExecutionOutcome.Failed, WorkReviewVerdict.Failed, [], "Cause", "Recommendation",
            DomainRecoveryDecision.Decompose, "Reason", 1, Provisioning.Now, [new WorkItemId(Guid.NewGuid())]).Value!;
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
        services.AddScoped<ICommandHandler<StartWorkExecutionCommand, WorkExecutionIdResponse>,
            Cylon.Tests.Application.WorkExecutions.LegacyReviewExecutionFixture>();
        services.AddScoped<ICommandHandler<CompleteWorkExecutionCommand, WorkExecutionIdResponse>,
            Cylon.Tests.Application.WorkExecutions.LegacyReviewExecutionFixture>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static DomainWorkItemChildSpecification[] Children(WorkItemId parent)
    {
        var one = new WorkItemId(Guid.NewGuid());
        return
        [
            new(one, parent, "Recover first", "First recovery description", DomainWorkItemKind.General, [], []),
            new(new WorkItemId(Guid.NewGuid()), parent, "Recover second", "Second recovery description", DomainWorkItemKind.General, [one], [])
        ];
    }

    private static async Task<(WorkItemId, WorkActorId, WorkExecutionId, VerificationCriterion)> Seed(
        IServiceProvider sp, DomainWorkExecutionOutcome outcome, WorkItemId[]? dependencies = null)
    {
        var bus = sp.GetRequiredService<ICommandBus>();
        var actor = await bus.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new("Executor", null, ContractContext(Provisioning)));
        Assert.True(actor.IsSuccessGetValue(out var actorResponse), actor.Error?.ToString());
        var actorId = new WorkActorId(actorResponse.Id);
        var context = Provisioning with { ActorId = actorId };
        var item = await bus.SendAsync<CreateWorkItemCommand, WorkItemIdResponse>(
            new("Parent", "Parent description", DomainWorkItemKind.General.ToContract(), ContractContext(context)));
        Assert.True(item.IsSuccessGetValue(out var itemResponse), item.Error?.ToString());
        var itemId = new WorkItemId(itemResponse.Id);
        var criterion = new VerificationCriterion
        {
            Id = new VerificationCriterionId(Guid.NewGuid()),
            Description = "Check parent result",
            VerificationMethod = VerificationMethod.Manual,
            VerificationHint = "Keep exact hint"
        };
        Assert.True((await bus.SendAsync<SetWorkItemVerificationCriteriaCommand, WorkItemIdResponse>(
            new(itemId.Value, [ContractCriterion(criterion)], ContractContext(context)))).IsSuccess);
        if (dependencies is not null)
            Assert.True((await bus.SendAsync<SetWorkItemDependenciesCommand, WorkItemIdResponse>(
                new(itemId.Value, dependencies.Select(dependency => dependency.Value).ToArray(),
                    ContractContext(context)))).IsSuccess);
        Assert.True((await bus.SendAsync<MarkWorkItemReadyCommand, WorkItemIdResponse>(
            new(itemId.Value, ContractContext(context)))).IsSuccess);
        var execution = await Execute(bus, itemId, context, outcome);
        return (itemId, actorId, execution, criterion);
    }

    private static async Task<WorkExecutionId> Execute(
        ICommandBus bus, WorkItemId item, DomainMutationContext context, DomainWorkExecutionOutcome outcome)
    {
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, null, null, ContractContext(context)));
        Assert.True(started.IsSuccessGetValue(out var executionResponse), started.Error?.ToString());
        var executionId = new WorkExecutionId(executionResponse.Id);
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Value, executionId.Value, outcome.ToContract(), "Execution summary", ContractContext(context)));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        return executionId;
    }

    private static ContractMutationContext ContractContext(DomainMutationContext context) =>
        new(context.ActorId.Value, context.Now);

    private static ContractVerificationCriterion ContractCriterion(VerificationCriterion criterion) =>
        new()
        {
            Id = criterion.Id.Value,
            Description = criterion.Description,
            VerificationMethod = criterion.VerificationMethod.ToContract(),
            VerificationHint = criterion.VerificationHint
        };

    private static ContractWorkItemChildSpecification[] ContractChildren(
        IEnumerable<DomainWorkItemChildSpecification> children) =>
        children.Select(child => new ContractWorkItemChildSpecification(
            child.Id.Value,
            child.ParentId.Value,
            child.Title,
            child.Description,
            child.Kind.ToContract(),
            child.Dependencies.Select(dependency => dependency.Value).ToArray(),
            child.VerificationCriteria.Select(ContractCriterion).ToArray())).ToArray();

    private object? Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
