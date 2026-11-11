using Cylon.Application.Auditing;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.WorkExecutions;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Middleware;
using Xin.Libs.Results;
using WorkExecutionOutcome = Cylon.Application.Contracts.WorkExecutions.WorkExecutionOutcome;

namespace Cylon.Tests.Application.WorkExecutions;

public sealed class CallerExecutionCommandTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(AttributionKind.Human, null, null)]
    [InlineData(AttributionKind.Agent, " actual provider ", " actual model ")]
    public async Task Commands_WithoutActorStores_PersistDistinctCallerClaimsAndHistory(
        AttributionKind kind, string? providerName, string? model)
    {
        Guid executionId;
        WorkItemId itemId;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var item = await Seed(sp);
            itemId = item.Id;
            var bus = sp.GetRequiredService<ICommandBus>();
            var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, providerName, model, Context(kind, "starter"), item.Version));
            Assert.True(started.IsSuccess, started.Error?.ToString());
            executionId = started.Value!.Id;
            var active = (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
            Assert.Equal(WorkItemStatus.InProgress, active.Status);
            Assert.Equal(1, active.AttemptCount);
            var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId.Value, executionId, WorkExecutionOutcome.Succeeded, "Completed",
                    Context(kind == AttributionKind.Human ? AttributionKind.Agent : AttributionKind.Human,
                        "different caller", Now.AddMinutes(1)), active.Version));
            Assert.True(completed.IsSuccess, completed.Error?.ToString());
        }

        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var services = reopenedScope.ServiceProvider;
        var execution = (await services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(new(executionId))).Value!;
        Assert.Equal("starter", execution.StartAttribution.Label);
        Assert.Equal((Cylon.Domain.AttributionKind)kind, execution.StartAttribution.Kind);
        Assert.Equal("different caller", execution.CompletionAttribution!.Label);
        Assert.NotEqual(execution.StartAttribution.Kind, execution.CompletionAttribution.Kind);
        Assert.Null(execution.LegacyExecutorId);
        Assert.Null(execution.LegacyExecutorKind);
        Assert.Equal(providerName, execution.Provider);
        Assert.Equal(model, execution.Model);
        var itemAfter = (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(itemId)).Value!;
        Assert.Equal(WorkItemStatus.AwaitingReview, itemAfter.Status);
        Assert.Equal(execution.Id, itemAfter.CurrentExecutionId);
        var history = await services.GetRequiredService<IWorkExecutionReadStore>().ReadForWorkItemAsync(itemId.Value);
        var attempt = Assert.Single(history.Value!);
        Assert.Equal("starter", attempt.StartAttribution!.Label);
        Assert.Equal("different caller", attempt.CompletionAttribution!.Label);
        Assert.Equal(providerName, attempt.Provider);
        Assert.Equal(model, attempt.Model);
        var audit = services.GetRequiredService<IAuditLog>();
        foreach (var id in new[] { itemId.Value, executionId })
        {
            var entries = await audit.ReadAsync(id);
            Assert.Equal(2, entries.Count);
            Assert.All(entries, entry => Assert.Null(entry.ActorId));
            Assert.Equal(["starter", "different caller"], entries.Select(entry => entry.Attribution.Label));
        }
    }

    [Theory]
    [InlineData(AttributionKind.Agent, null, "model")]
    [InlineData(AttributionKind.Agent, "provider", null)]
    [InlineData(AttributionKind.Agent, " ", "model")]
    [InlineData(AttributionKind.Agent, "provider", " ")]
    [InlineData(AttributionKind.Human, "", null)]
    [InlineData(AttributionKind.Human, null, "model")]
    public async Task Start_InvalidAttemptMetadata_PreservesItemAndAudit(
        AttributionKind kind, string? providerName, string? model)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var item = await Seed(sp);
        var result = await sp.GetRequiredService<ICommandBus>()
            .SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Id.Value, providerName, model, Context(kind), item.Version));
        Assert.True(result.IsFailure);
        Assert.Equal(WorkItemStatus.Ready,
            (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item.Id)).Value!.Status);
        Assert.Empty((await sp.GetRequiredService<IWorkExecutionReadStore>().ReadForWorkItemAsync(item.Id.Value)).Value!);
        Assert.Empty(await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commands_LegacyOrMissingContext_ReturnValidationWithoutActorLookup(bool missing)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var item = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var context = missing ? null! : new MutationContext(Guid.NewGuid(), Now);
        var started = await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Id.Value, null, null, context));
        Assert.True(started.IsFailure);
        Assert.IsType<ValidationError>(started.Error);
        var completed = await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            new(item.Id.Value, Guid.NewGuid(), WorkExecutionOutcome.Succeeded, "Summary", context));
        Assert.True(completed.IsFailure);
        Assert.IsType<ValidationError>(completed.Error);
        Assert.Empty(await sp.GetRequiredService<IAuditLog>().ReadAllAsync());
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 0)]
    [InlineData(true, 2)]
    public async Task Commands_InvalidOrStaleVersion_PreserveStateAndAudit(bool complete, int expected)
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var item = await Seed(sp);
        var bus = sp.GetRequiredService<ICommandBus>();
        var id = complete
            ? (await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Id.Value, null, null, Context(AttributionKind.Human), item.Version))).Value!.Id
            : Guid.NewGuid();
        var audit = sp.GetRequiredService<IAuditLog>();
        var before = await audit.ReadAllAsync();
        var result = complete
            ? await bus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Id.Value, id, WorkExecutionOutcome.Succeeded, "Summary",
                    Context(AttributionKind.Agent), expected))
            : await bus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Id.Value, null, null, Context(AttributionKind.Human), expected));
        Assert.True(result.IsFailure);
        Assert.Equal(before, await audit.ReadAllAsync());
        Assert.Equal(complete ? WorkItemStatus.InProgress : WorkItemStatus.Ready,
            (await sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item.Id)).Value!.Status);
        if (complete)
            Assert.False((await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
                .LoadAsync(new(id))).Value!.IsCompleted);
    }

    [Fact]
    public async Task Completion_LegacyPendingExecution_DoesNotRequireStoredExecutor()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        var item = await Seed(sp);
        var legacyActor = WorkActorMutations.CreateHuman("Historical executor",
            new(new WorkActorId(Guid.NewGuid()), Now)).Value!.Item1;
        WorkExecutionId executionId = default;
        Assert.True((await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var items = sp.GetRequiredService<IStore<WorkItem, WorkItemId>>();
            var loaded = (await items.LoadAsync(item.Id, ct)).Value!;
            var started = loaded.StartExecution(legacyActor, [], null, null, new(legacyActor.Id, Now)).Value!;
            executionId = started.Item2.Id;
            Assert.True((await items.SaveAsync(loaded, ct)).IsSuccess);
            return sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>().Add(started.Item2);
        })).IsSuccess);

        var result = await sp.GetRequiredService<ICommandBus>()
            .SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(item.Id.Value, executionId.Value, WorkExecutionOutcome.Abandoned, "Settled legacy attempt",
                    Context(AttributionKind.Agent, "new caller")));

        Assert.True(result.IsSuccess, result.Error?.ToString());
        var execution = (await sp.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(executionId)).Value!;
        Assert.Equal(legacyActor.Id, execution.LegacyExecutorId);
        Assert.Equal(Cylon.Domain.AttributionSource.Legacy, execution.StartAttribution.Source);
        Assert.Equal("new caller", execution.CompletionAttribution!.Label);
    }

    [Fact]
    public async Task Completion_MigratedLegacyExecution_UsesProductionHandlerWithoutActorStores()
    {
        Sql(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));
        SqliteDatabaseInitializer.Initialize(_database.Path);
        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var itemId = Guid.Parse("20000000-0000-4000-8000-000000000001");
        var executionId = Guid.Parse("30000000-0000-4000-8000-000000000001");
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var item = (await items.LoadAsync(new WorkItemId(itemId))).Value!;

        var result = await services.GetRequiredService<ICommandBus>()
            .SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
                new(itemId, executionId, WorkExecutionOutcome.Succeeded, "Completed after migration.",
                    Context(AttributionKind.Human, "new completion caller"), item.Version));

        Assert.True(result.IsSuccess, result.Error?.ToString());
        var execution = (await services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>()
            .LoadAsync(new WorkExecutionId(executionId))).Value!;
        Assert.Equal(new WorkActorId(Guid.Parse("12000000-0000-4000-8000-000000000001")),
            execution.LegacyExecutorId);
        Assert.Equal("legacy-provider", execution.Provider);
        Assert.Equal("legacy-model", execution.Model);
        Assert.Equal("new completion caller", execution.CompletionAttribution!.Label);
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
    }

    private static MutationContext Context(AttributionKind kind, string? label = null, DateTimeOffset? now = null) =>
        MutationContext.ForCaller(new(kind, label, AttributionSource.Caller), now ?? Now);

    private static async Task<WorkItem> Seed(IServiceProvider services)
    {
        var item = WorkItem.New(new(Guid.NewGuid()), null, "Item", "Description", 1,
            WorkItemStatus.Backlog, WorkItemKind.General, [], [], Now, null, null, 0).Value!;
        var store = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var unit = services.GetRequiredService<IUnitOfWork>();
        Assert.True((await unit.ExecuteAsync(ct => Task.FromResult(store.Add(item)))).IsSuccess);
        Assert.True((await unit.ExecuteAsync(async ct =>
        {
            var loaded = (await store.LoadAsync(item.Id, ct)).Value!;
            Assert.True(loaded.MarkReady(new(new WorkActorId(Guid.NewGuid()), Now)).IsSuccess);
            return await store.SaveAsync(loaded, ct);
        })).IsSuccess);
        return (await store.LoadAsync(item.Id)).Value!;
    }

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
            throw new InvalidOperationException("Execution commands must not resolve actor storage."));
        services.AddScoped<IStore<AgentProfile, AgentProfileId>>(_ =>
            throw new InvalidOperationException("Execution commands must not resolve profile storage."));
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
