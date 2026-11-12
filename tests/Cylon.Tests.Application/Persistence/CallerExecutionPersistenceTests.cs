using Cylon.Application;
using Cylon.Application.WorkExecutions;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkExecutions;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Persistence;

public sealed class CallerExecutionPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 10, 0, 0, TimeSpan.Zero);
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(AttributionKind.Human)]
    [InlineData(AttributionKind.Agent)]
    public async Task CallerExecution_RoundTripsSeparateAttributionAndExactMetadata(AttributionKind startKind)
    {
        Guid itemId;
        var startProvider = startKind == AttributionKind.Agent ? " supplied provider " : null;
        var startModel = startKind == AttributionKind.Agent ? " supplied model " : null;
        var completionKind = startKind == AttributionKind.Human ? AttributionKind.Agent : AttributionKind.Human;
        var startAttribution = CallerAttribution.CreateCaller(startKind, "start caller").Value!;
        var completionAttribution = CallerAttribution.CreateCaller(completionKind, "completion caller").Value!;
        var startContext = MutationContext.ForCaller(startAttribution, Now.AddMinutes(2));
        var completionContext = MutationContext.ForCaller(completionAttribution, Now.AddMinutes(3));
        var executionId = default(WorkExecutionId);

        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var services = scope.ServiceProvider;
            var unit = services.GetRequiredService<IUnitOfWork>();
            var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
            var executions = services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
            var item = WorkItemMutations.Create(null, "Caller attempt", "Persist caller attribution.",
                WorkItemKind.General, [], [], new WorkItemDependencyGraph([]),
                new MutationContext(new WorkActorId(Guid.NewGuid()), Now)).Value!.Item1;
            itemId = item.Id.Value;
            Assert.True((await unit.ExecuteAsync(_ => Task.FromResult(items.Add(item)))).IsSuccess);
            Assert.True((await unit.ExecuteAsync(async ct =>
            {
                var loaded = (await items.LoadAsync(item.Id, ct)).Value!;
                Assert.True(loaded.MarkReady(new MutationContext(
                    new WorkActorId(Guid.NewGuid()), Now.AddMinutes(1))).IsSuccess);
                return await items.SaveAsync(loaded, ct);
            })).IsSuccess);

            Assert.True((await unit.ExecuteAsync(async ct =>
            {
                var loaded = (await items.LoadAsync(item.Id, ct)).Value!;
                var started = loaded.StartExecution([], startProvider, startModel, startContext);
                Assert.True(started.IsSuccess, started.Error?.ToString());
                var (updated, execution, _) = started.ToValueOrThrow();
                Assert.True((await items.SaveAsync(updated, ct)).IsSuccess);
                Assert.True(executions.Add(execution).IsSuccess);
                executionId = execution.Id;
                return Result<Unit>.Success();
            })).IsSuccess);

            Sql("""
                CREATE TRIGGER execution_completion_failure BEFORE UPDATE ON work_executions
                BEGIN SELECT RAISE(ABORT, 'Injected execution completion failure'); END;
                """);
            await Assert.ThrowsAsync<SqliteException>(async () => await unit.ExecuteAsync(async ct =>
            {
                var loadedItem = (await items.LoadAsync(new WorkItemId(itemId), ct)).Value!;
                var loadedExecution = (await executions.LoadAsync(executionId, ct)).Value!;
                var completed = loadedItem.CompleteExecution(loadedExecution,
                    WorkExecutionOutcome.Succeeded, "Completion rolls back.", completionContext);
                Assert.True(completed.IsSuccess, completed.Error?.ToString());
                var (updatedItem, updatedExecution, _) = completed.ToValueOrThrow();
                Assert.True((await items.SaveAsync(updatedItem, ct)).IsSuccess);
                return await executions.SaveAsync(updatedExecution, ct);
            }));
            Sql("DROP TRIGGER execution_completion_failure");
            Assert.Equal(WorkItemStatus.InProgress,
                (await items.LoadAsync(new WorkItemId(itemId))).Value!.Status);
            Assert.False((await executions.LoadAsync(executionId)).Value!.IsCompleted);

            Assert.True((await unit.ExecuteAsync(async ct =>
            {
                var loadedItem = (await items.LoadAsync(new WorkItemId(itemId), ct)).Value!;
                var loadedExecution = (await executions.LoadAsync(executionId, ct)).Value!;
                var completed = loadedItem.CompleteExecution(loadedExecution,
                    WorkExecutionOutcome.Succeeded, "Completed by another caller.", completionContext);
                Assert.True(completed.IsSuccess, completed.Error?.ToString());
                var (updatedItem, updatedExecution, _) = completed.ToValueOrThrow();
                Assert.True((await items.SaveAsync(updatedItem, ct)).IsSuccess);
                return await executions.SaveAsync(updatedExecution, ct);
            })).IsSuccess);
        }

        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        Assert.Equal(DBNull.Value, Sql($"SELECT executor_id FROM work_executions WHERE id = '{executionId.Value}'"));
        var history = await reopenedScope.ServiceProvider
            .GetRequiredService<IWorkExecutionReadStore>()
            .ReadForWorkItemAsync(itemId);
        var executionHistory = Assert.Single(history.Value!);
        Assert.Equal(executionId.Value, executionHistory.Id);
        object? legacyExecutorId = executionHistory.ExecutorId;
        object? legacyExecutorKind = executionHistory.ExecutorKind;
        Assert.Null(legacyExecutorId);
        Assert.Null(legacyExecutorKind);
        Assert.Equal(startProvider, executionHistory.Provider);
        Assert.Equal(startModel, executionHistory.Model);
        Assert.Equal(new Cylon.Application.Contracts.CallerAttribution(
            (Cylon.Application.Contracts.AttributionKind)startKind, "start caller",
            Cylon.Application.Contracts.AttributionSource.Caller), executionHistory.StartAttribution);
        Assert.Equal(new Cylon.Application.Contracts.CallerAttribution(
            (Cylon.Application.Contracts.AttributionKind)completionKind, "completion caller",
            Cylon.Application.Contracts.AttributionSource.Caller), executionHistory.CompletionAttribution);
    }

    [Fact]
    public async Task LegacyOpenExecution_WithoutActorRecord_LoadsAndCompletes()
    {
        Sql(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));
        SqliteDatabaseInitializer.Initialize(_database.Path);
        var caller = CallerAttribution.CreateCaller(AttributionKind.Human, "completion operator").Value!;
        var context = MutationContext.ForCaller(caller, Now);
        var itemId = new WorkItemId(Guid.Parse("20000000-0000-4000-8000-000000000001"));
        var executionId = new WorkExecutionId(Guid.Parse("30000000-0000-4000-8000-000000000001"));

        using var provider = Provider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var items = services.GetRequiredService<IStore<WorkItem, WorkItemId>>();
        var executions = services.GetRequiredService<IStore<WorkExecution, WorkExecutionId>>();
        var completed = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
        {
            var item = (await items.LoadAsync(itemId, ct)).Value!;
            var execution = (await executions.LoadAsync(executionId, ct)).Value!;
            Assert.Equal(3, execution.AttemptNumber);
            Assert.Equal("legacy-provider", execution.Provider);
            Assert.Equal("legacy-model", execution.Model);
            Assert.Equal(new WorkActorId(Guid.Parse("12000000-0000-4000-8000-000000000001")),
                execution.LegacyExecutorId);
            Assert.True(item.CompleteExecution(execution, WorkExecutionOutcome.Succeeded,
                "Completed without an actor record.", context).IsSuccess);
            Assert.True((await items.SaveAsync(item, ct)).IsSuccess);
            return await executions.SaveAsync(execution, ct);
        });

        Assert.True(completed.IsSuccess, completed.Error?.ToString());
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        var saved = (await executions.LoadAsync(executionId)).Value!;
        Assert.Equal(executionId, saved.Id);
        Assert.Equal(itemId, saved.WorkItemId);
        Assert.Equal(3, saved.AttemptNumber);
        Assert.Equal("legacy-provider", saved.Provider);
        Assert.Equal("legacy-model", saved.Model);
        Assert.Equal(new WorkActorId(Guid.Parse("12000000-0000-4000-8000-000000000001")),
            saved.LegacyExecutorId);
        Assert.Equal(caller, saved.CompletionAttribution);
        Assert.Equal(new DateTimeOffset(2026, 11, 7, 10, 10, 0, TimeSpan.Zero), saved.StartedAt);
    }

    private ServiceProvider Provider() => new ServiceCollection()
        .AddApplicationFrameworkServices()
        .AddSqlitePersistence(_database.Path)
        .BuildServiceProvider();

    private object? Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
