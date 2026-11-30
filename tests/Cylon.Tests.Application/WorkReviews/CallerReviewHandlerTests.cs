using Cylon.Application;
using Cylon.Application.Auditing;
using Cylon.Application.WorkExecutions;
using Cylon.Application.WorkItems;
using Cylon.Application.WorkReviews;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Domain.WorkReviews;
using DomainMutationContext = Cylon.Domain.MutationContext;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using Cylon.Application.Contracts;
using ContractAttributionKind = Cylon.Application.Contracts.AttributionKind;
using ContractAttributionSource = Cylon.Application.Contracts.AttributionSource;
using ContractCallerAttribution = Cylon.Application.Contracts.CallerAttribution;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using ContractWorkItemDifficulty = Cylon.Application.Contracts.WorkItems.WorkItemDifficulty;
using ContractWorkItemKind = Cylon.Application.Contracts.WorkItems.WorkItemKind;
using ContractVerificationCriterion = Cylon.Application.Contracts.WorkItems.VerificationCriterion;
using ContractWorkReviewCriterionInput = Cylon.Application.Contracts.WorkReviews.WorkReviewCriterionInput;
using ContractStartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;
using ContractCompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;
using ContractWorkExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;
using ContractCreateWorkItemCommand = Cylon.Application.Contracts.WorkItems.CreateWorkItemCommand;
using ContractMarkWorkItemReadyCommand = Cylon.Application.Contracts.WorkItems.MarkWorkItemReadyCommand;
using ContractSetWorkItemVerificationCriteriaCommand =
    Cylon.Application.Contracts.WorkItems.SetWorkItemVerificationCriteriaCommand;
using ContractRecordFailedWorkReviewCommand =
    Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewCommand;
using ContractRecordFailedWorkReviewAndDecomposeCommand =
    Cylon.Application.Contracts.WorkReviews.RecordFailedWorkReviewAndDecomposeCommand;
using ContractRecoveryDecision = Cylon.Application.Contracts.WorkReviews.WorkRecoveryDecision;
using ContractWorkItemChildSpecification =
    Cylon.Application.Contracts.WorkItems.WorkItemChildSpecification;
using ContractRecordSuccessfulWorkReviewCommand =
    Cylon.Application.Contracts.WorkReviews.RecordSuccessfulWorkReviewCommand;
using WorkExecutionIdResponse = Cylon.Application.Contracts.WorkExecutions.WorkExecutionIdResponse;
using WorkItemIdResponse = Cylon.Application.Contracts.WorkItems.WorkItemIdResponse;
using WorkReviewIdResponse = Cylon.Application.Contracts.WorkReviews.WorkReviewIdResponse;

namespace Cylon.Tests.Application.WorkReviews;

public sealed class CallerReviewHandlerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(ContractAttributionKind.Human)]
    [InlineData(ContractAttributionKind.Agent)]
    public async Task SuccessfulReview_RecordsIndependentCallerClaimWithoutActorStore(ContractAttributionKind reviewerKind)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, executionId, criterionId) =
            await SeedExecution(services, ContractWorkExecutionOutcome.Succeeded);
        var bus = services.GetRequiredService<ICommandBus>();

        var pendingItem = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(new WorkItemId(itemId))).Value!;
        var auditBefore = await services.GetRequiredService<IAuditLog>().ReadAllAsync();
        var stale = await bus.SendAsync<ContractRecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(itemId, executionId, [new ContractWorkReviewCriterionInput(criterionId, true)],
                Context(reviewerKind, "reviewer", 5), pendingItem.Version - 1));
        Assert.True(stale.IsFailure);
        Assert.Equal(auditBefore, await services.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));

        var reviewed = await bus.SendAsync<ContractRecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            new(itemId, executionId, [new ContractWorkReviewCriterionInput(criterionId, true)],
                Context(reviewerKind, "reviewer", 5)));

        Assert.True(reviewed.IsSuccess, reviewed.Error?.ToString());
        var review = (await services.GetRequiredService<IStore<WorkReview, WorkReviewId>>()
            .LoadAsync(new WorkReviewId(reviewed.Value!.Id))).Value!;
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal("reviewer", review.ReviewAttribution!.Label);
        Assert.Equal((Cylon.Domain.AttributionKind)reviewerKind, review.ReviewAttribution.Kind);
        Assert.Equal("starter", (await services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(new WorkExecutionId(executionId))).Value!.StartAttribution.Label);
        Assert.Equal("completer", (await services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(new WorkExecutionId(executionId))).Value!.CompletionAttribution!.Label);
        var history = await services.GetRequiredService<IWorkReviewReadStore>().ReadForWorkItemAsync(itemId);
        var readModel = Assert.Single(history.Value!);
        Assert.Null(readModel.ExecutorId);
        Assert.Null(readModel.ReviewerId);
        Assert.Null(readModel.IsSelfReview);
        Assert.Equal("reviewer", readModel.ReviewAttribution!.Label);
        Assert.Equal(ContractAttributionSource.Caller, readModel.ReviewAttribution.Source);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.All(await services.GetRequiredService<IAuditLog>().ReadAsync(reviewed.Value.Id),
            entry => Assert.Null(entry.ActorId));
    }

    [Theory]
    [InlineData(ContractAttributionKind.Human)]
    [InlineData(ContractAttributionKind.Agent)]
    public async Task FailedReview_RecordsCallerClaimWithoutActorStore(ContractAttributionKind reviewerKind)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, executionId, _) = await SeedExecution(services, ContractWorkExecutionOutcome.Failed);

        var reviewed = await services.GetRequiredService<ICommandBus>()
            .SendAsync<ContractRecordFailedWorkReviewCommand, WorkReviewIdResponse>(
                new(itemId, executionId, ContractRecoveryDecision.Retry, "Failure", "Retry", null,
                    Context(reviewerKind, "reviewer", 5)));

        Assert.True(reviewed.IsSuccess, reviewed.Error?.ToString());
        var review = (await services.GetRequiredService<IStore<WorkReview, WorkReviewId>>()
            .LoadAsync(new WorkReviewId(reviewed.Value!.Id))).Value!;
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal("reviewer", review.ReviewAttribution!.Label);
        Assert.Equal(WorkRecoveryDecision.Retry, review.RecoveryDecision);
        Assert.Equal(WorkItemStatus.Ready,
            (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(itemId))).Value!.Status);
    }

    [Theory]
    [InlineData(ContractAttributionKind.Human)]
    [InlineData(ContractAttributionKind.Agent)]
    public async Task DecompositionReview_RecordsCallerClaimWithoutActorStore(ContractAttributionKind reviewerKind)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, executionId, _) = await SeedExecution(services, ContractWorkExecutionOutcome.Failed);
        var childId = Guid.NewGuid();

        var reviewed = await services.GetRequiredService<ICommandBus>()
            .SendAsync<ContractRecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
                new(itemId, executionId, "Failure", "Decompose", "Reason", true,
                    [new ContractWorkItemChildSpecification(
                        childId, itemId, "Recovery", "Recover the work item.", ContractWorkItemKind.General, [], [],
                        reviewerKind == ContractAttributionKind.Agent ? ContractWorkItemDifficulty.Low : null)],
                    Context(reviewerKind, "reviewer", 5)));

        Assert.True(reviewed.IsSuccess, reviewed.Error?.ToString());
        var review = (await services.GetRequiredService<IStore<WorkReview, WorkReviewId>>()
            .LoadAsync(new WorkReviewId(reviewed.Value!.Id))).Value!;
        Assert.Null(review.LegacyReviewerId);
        Assert.Null(review.IsSelfReview);
        Assert.Equal("reviewer", review.ReviewAttribution!.Label);
        Assert.Equal(ContractRecoveryDecision.Decompose.ToDomain(), review.RecoveryDecision);
        Assert.Single(review.RecoveryChildIds);
        Assert.Equal(review.RecoveryChildIds,
            (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(itemId))).Value!.Dependencies);
        Assert.Equal(WorkItemStatus.Ready,
            (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(itemId))).Value!.Status);
    }

    [Fact]
    public async Task CallerReview_ReviewsLegacyPendingExecutionWithoutActorRows()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (itemId, criterionId) = await SeedReadyItem(services);
        var legacyActor = WorkActorMutations.CreateHuman("Historical executor",
            new(new WorkActorId(Guid.NewGuid()), Now.AddMinutes(3))).Value!.Item1;
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var executions = services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        WorkExecutionId executionId = default;
        Assert.True((await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var item = (await items.LoadAsync(new WorkItemId(itemId), ct)).Value!;
            var started = item.StartExecution(legacyActor, [], null, null,
                new DomainMutationContext(legacyActor.Id, Now.AddMinutes(3))).Value!;
            executionId = started.Item2.Id;
            var savedItem = await items.SaveAsync(item, ct);
            if (savedItem.IsFailure)
                return savedItem;
            return executions.Add(started.Item2);
        })).IsSuccess);
        Assert.True((await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var item = (await items.LoadAsync(new WorkItemId(itemId), ct)).Value!;
            var execution = (await executions.LoadAsync(executionId, ct)).Value!;
            var completed = item.CompleteExecution(execution, legacyActor, WorkExecutionOutcome.Succeeded,
                "Historical completion", new DomainMutationContext(legacyActor.Id, Now.AddMinutes(4)));
            if (!completed.IsSuccessGetValue(out _))
                return completed.Error.ToFailureResult<Unit>();
            var savedItem = await items.SaveAsync(item, ct);
            if (savedItem.IsFailure)
                return savedItem;
            return await executions.SaveAsync(execution, ct);
        })).IsSuccess);

        var reviewed = await services.GetRequiredService<ICommandBus>()
            .SendAsync<ContractRecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(itemId, executionId.Value, [new ContractWorkReviewCriterionInput(criterionId, true)],
                    Context(ContractAttributionKind.Agent, "new reviewer", 5)));

        Assert.True(reviewed.IsSuccess, reviewed.Error?.ToString());
        var history = await services.GetRequiredService<IWorkReviewReadStore>().ReadForWorkItemAsync(itemId);
        var readModel = Assert.Single(history.Value!);
        Assert.Equal(legacyActor.Id.Value, readModel.ExecutorId);
        Assert.Null(readModel.ReviewerId);
        Assert.Null(readModel.IsSelfReview);
        Assert.Equal("new reviewer", readModel.ReviewAttribution!.Label);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
    }

    [Fact]
    public async Task CallerReview_MigratedLegacyPendingReview_UsesProductionHandlerWithoutActorStores()
    {
        Sql(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));
        SqliteDatabaseInitializer.Initialize(_database.Path);
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var itemId = Guid.Parse("20000000-0000-4000-8000-000000000002");
        var executionId = Guid.Parse("30000000-0000-4000-8000-000000000002");
        var criterionId = Guid.Parse("21000000-0000-4000-8000-000000000002");

        var reviewed = await services.GetRequiredService<ICommandBus>()
            .SendAsync<ContractRecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
                new(itemId, executionId, [new ContractWorkReviewCriterionInput(criterionId, true)],
                    Context(ContractAttributionKind.Agent, "new reviewer", 5)));

        Assert.True(reviewed.IsSuccess, reviewed.Error?.ToString());
        var readModel = Assert.Single((await services.GetRequiredService<IWorkReviewReadStore>()
            .ReadForWorkItemAsync(itemId)).Value!);
        Assert.Equal(Guid.Parse("12000000-0000-4000-8000-000000000002"), readModel.ExecutorId);
        Assert.Null(readModel.ReviewerId);
        Assert.Null(readModel.IsSelfReview);
        Assert.Equal("new reviewer", readModel.ReviewAttribution!.Label);
        Assert.Equal(WorkItemStatus.Done,
            (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>()
                .LoadAsync(new WorkItemId(itemId))).Value!.Status);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
    }

    private static async Task<(Guid ItemId, Guid ExecutionId, Guid CriterionId)> SeedExecution(
        IServiceProvider services, ContractWorkExecutionOutcome outcome)
    {
        var bus = services.GetRequiredService<ICommandBus>();
        var (itemId, criterionId) = await SeedReadyItem(services);
        var started = await bus.SendAsync<ContractStartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId, null, null, Context(ContractAttributionKind.Human, "starter", 3)));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var completed = await bus.SendAsync<ContractCompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(itemId, started.Value!.Id, outcome, "Completed",
                Context(ContractAttributionKind.Agent, "completer", 4)));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        return (itemId, started.Value.Id, criterionId);
    }

    private static async Task<(Guid ItemId, Guid CriterionId)> SeedReadyItem(IServiceProvider services)
    {
        var bus = services.GetRequiredService<ICommandBus>();
        var criterionId = Guid.NewGuid();
        var item = await bus.SendAsync<ContractCreateWorkItemCommand, WorkItemIdResponse>(
            new("Item", "Description", ContractWorkItemKind.General, Context(ContractAttributionKind.Human, "owner", 0)));
        Assert.True(item.IsSuccess, item.Error?.ToString());
        Assert.True((await bus.SendAsync<ContractSetWorkItemVerificationCriteriaCommand, WorkItemIdResponse>(
            new(item.Value!.Id, [new ContractVerificationCriterion
            {
                Id = criterionId,
                Description = "Check the reviewed result.",
                VerificationMethod = VerificationMethod.Automated.ToContract()
            }], Context(ContractAttributionKind.Human, "editor", 1)))).IsSuccess);
        Assert.True((await bus.SendAsync<ContractMarkWorkItemReadyCommand, WorkItemIdResponse>(
            new(item.Value.Id, Context(ContractAttributionKind.Human, "operator", 2)))).IsSuccess);
        return (item.Value.Id, criterionId);
    }

    private static ContractMutationContext Context(ContractAttributionKind kind, string label, int minute) =>
        ContractMutationContext.ForCaller(
            new ContractCallerAttribution(kind, label, ContractAttributionSource.Caller), Now.AddMinutes(minute));

    private ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(UnitOfWorkMiddleware<,>));
        services.AddScoped(typeof(ICommandMiddleware<,>), typeof(DispatchEventsMiddleware<,>));
        services.AddCommandHandlersFromAssembly(typeof(StartWorkExecutionHandler).Assembly);
        services.AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddSqlitePersistence(_database.Path);
        services.AddScoped<IStore<WorkActor, WorkActorId>>(_ =>
            throw new InvalidOperationException("Review handlers must not resolve actor storage."));
        services.AddScoped<IStore<AgentProfile, AgentProfileId>>(_ =>
            throw new InvalidOperationException("Review handlers must not resolve profile storage."));
        return services.BuildServiceProvider();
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
