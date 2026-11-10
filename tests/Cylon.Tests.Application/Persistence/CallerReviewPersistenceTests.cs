using Cylon.Application;
using Cylon.Application.Auditing;
using Cylon.Application.WorkExecutions;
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
using ContractAttributionKind = Cylon.Application.Contracts.AttributionKind;
using ContractAttributionSource = Cylon.Application.Contracts.AttributionSource;
using ContractCallerAttribution = Cylon.Application.Contracts.CallerAttribution;
using ContractMutationContext = Cylon.Application.Contracts.MutationContext;
using ContractCompleteWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.CompleteWorkExecutionCommand;
using ContractStartWorkExecutionCommand = Cylon.Application.Contracts.WorkExecutions.StartWorkExecutionCommand;
using ContractWorkExecutionIdResponse = Cylon.Application.Contracts.WorkExecutions.WorkExecutionIdResponse;
using ContractWorkExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;
using DomainWorkExecutionOutcome = Cylon.Domain.WorkExecutions.WorkExecutionOutcome;

namespace Cylon.Tests.Application.Persistence;

public sealed class CallerReviewPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task CallerReview_RoundTripsAttributionAndUnknownLegacyClaimsWithoutActorRows()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (item, _, review) = await CreateCallerReviewAsync(services);
        var reviews = services.GetRequiredService<IStore<WorkReview, WorkReviewId>>();

        var saved = await services.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(cancellationToken => Task.FromResult(reviews.Add(review)));

        Assert.True(saved.IsSuccess, saved.Error?.ToString());
        var loaded = (await reviews.LoadAsync(review.Id)).Value!;
        Assert.Null(loaded.LegacyExecutorId);
        Assert.Null(loaded.LegacyReviewerId);
        Assert.Null(loaded.IsSelfReview);
        Assert.Equal(review.ReviewAttribution, loaded.ReviewAttribution);
        Assert.Equal(review.CriterionResults, loaded.CriterionResults);

        var history = await services.GetRequiredService<IWorkReviewReadStore>()
            .ReadForWorkItemAsync(item.Id.Value);
        var readModel = Assert.Single(history.Value!);
        Assert.Null(readModel.ExecutorId);
        Assert.Null(readModel.ReviewerId);
        Assert.Null(readModel.IsSelfReview);
        Assert.Equal(new ContractCallerAttribution(
            ContractAttributionKind.Agent, "reviewer", ContractAttributionSource.Caller),
            readModel.ReviewAttribution);
        Assert.Equal(review.CriterionResults.Single().Description,
            readModel.CriterionResults.Single().Description);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.Equal(0L, Sql("""
            SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews')
            WHERE "table" = 'work_actors'
            """));
        Assert.Equal(1L, Sql("""
            SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews')
            WHERE "table" = 'work_executions'
            """));
    }

    [Fact]
    public async Task CallerReview_FailedTransactionLeavesNoReview()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var (item, _, review) = await CreateCallerReviewAsync(services);
        var reviews = services.GetRequiredService<IStore<WorkReview, WorkReviewId>>();

        var rolledBack = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync<Unit>(cancellationToken =>
        {
            var added = reviews.Add(review);
            if (added.IsFailure)
                return Task.FromResult(added);
            return Task.FromResult(Error.Validation("Abort the test transaction.").ToFailureResult<Unit>());
        });

        Assert.True(rolledBack.IsFailure);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_reviews"));
        Assert.Empty((await services.GetRequiredService<IWorkReviewReadStore>()
            .ReadForWorkItemAsync(item.Id.Value)).Value!);
    }

    private static async Task<(WorkItem Item, WorkExecution Execution, WorkReview Review)> CreateCallerReviewAsync(
        IServiceProvider services)
    {
        var itemId = new WorkItemId(Guid.NewGuid());
        var criterionId = new VerificationCriterionId(Guid.NewGuid());
        var criterion = new VerificationCriterion
        {
            Id = criterionId,
            Description = "Check caller review persistence.",
            VerificationMethod = VerificationMethod.Automated
        };
        var item = WorkItem.New(itemId, null, "Review storage", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], [criterion], Now, null, null, 0).Value!;
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unit = services.GetRequiredService<IUnitOfWork>();
        Assert.True((await unit.ExecuteAsync(cancellationToken => Task.FromResult(items.Add(item)))).IsSuccess);
        Assert.True((await unit.ExecuteAsync(async cancellationToken =>
        {
            var loaded = (await items.LoadAsync(itemId, cancellationToken)).Value!;
            var markedReady = loaded.MarkReady(new(new WorkActorId(Guid.NewGuid()), Now));
            if (markedReady.IsFailure)
                return markedReady.Error.ToFailureResult<Unit>();
            return await items.SaveAsync(loaded, cancellationToken);
        })).IsSuccess);

        var bus = services.GetRequiredService<ICommandBus>();
        var started = await bus.SendAsync<ContractStartWorkExecutionCommand, ContractWorkExecutionIdResponse>(
            new(itemId.Value, null, null, Context(AttributionKind.Human, "starter", Now.AddMinutes(1))));
        Assert.True(started.IsSuccess, started.Error?.ToString());
        var executionId = new WorkExecutionId(started.Value!.Id);
        var completed = await bus.SendAsync<ContractCompleteWorkExecutionCommand, ContractWorkExecutionIdResponse>(
            new(itemId.Value, executionId.Value, ContractWorkExecutionOutcome.Succeeded, "Completed",
                Context(AttributionKind.Agent, "completer", Now.AddMinutes(2))));
        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        var execution = (await services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(executionId)).Value!;
        var itemAfter = (await items.LoadAsync(itemId)).Value!;

        var reviewer = CallerAttribution.CreateCaller(AttributionKind.Agent, "reviewer").Value!;
        var review = WorkReview.NewCaller(new WorkReviewId(Guid.NewGuid()), itemId, executionId,
            execution.LegacyExecutorId, reviewer,
            DomainWorkExecutionOutcome.Succeeded, WorkReviewVerdict.Approved,
            [new(criterionId, criterion.Description, criterion.VerificationMethod, criterion.VerificationHint, true)],
            null, null, null, null, 1, Now.AddMinutes(3)).Value!;
        return (itemAfter, execution, review);
    }

    private static ContractMutationContext Context(AttributionKind kind, string label, DateTimeOffset now) =>
        ContractMutationContext.ForCaller(
            new ContractCallerAttribution((ContractAttributionKind)kind, label, ContractAttributionSource.Caller), now);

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
            throw new InvalidOperationException("Caller review persistence must not resolve actor storage."));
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
