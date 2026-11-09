using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.WorkActors;
using Cylon.Domain.WorkItems;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Persistence;

public sealed class SqliteSchemaMigrationTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();
    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task VersionOne_UpgradesWithoutChangingItemsOrAudit()
    {
        var context = new MutationContext(new WorkActorId(Guid.NewGuid()), DateTimeOffset.UtcNow);
        var item = WorkItemMutations.Create(null, "Legacy", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), context).Value!.Item1;
        var entry = new AuditEntry(Guid.NewGuid(), nameof(WorkItem), item.Id.Value, 1, context.ActorId,
            context.Now, "LegacyEvent", 1, "{\"legacy\":true}");
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
            {
                Assert.True(sp.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(item).IsSuccess);
                return await sp.GetRequiredService<IAuditLog>().AppendAsync(entry, ct);
            });
        }
        Sql("""
            DROP TABLE work_executions;
            DROP TABLE work_actors;
            DROP TABLE agent_profiles;
            PRAGMA user_version = 1;
            """);
        var payloadBefore = Sql("SELECT payload FROM work_items");
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var services = reopenedScope.ServiceProvider;
        Assert.Equal(item.Title, (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item.Id)).Value!.Title);
        Assert.Equal([entry], await services.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Equal(payloadBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(2L, Sql("PRAGMA user_version"));
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name IN ('work_executions', 'work_actors', 'agent_profiles')"));
    }

    [Fact]
    public void MissingVersionMetadata_DoesNotCreateSchemaOverExistingData()
    {
        Sql("CREATE TABLE existing_data (value TEXT); INSERT INTO existing_data VALUES ('keep')");
        using var provider = Provider();
        using var scope = provider.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal("keep", Sql("SELECT value FROM existing_data"));
        Assert.Equal(0L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'work_items'"));
    }

    [Fact]
    public void MigrationFailure_RollsBackTablesAndVersion()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Sql("""
            DROP TABLE work_executions;
            DROP TABLE work_actors;
            DROP TABLE agent_profiles;
            CREATE TABLE work_actors (id TEXT);
            PRAGMA user_version = 1;
            """);
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        Assert.Throws<SqliteException>(() => reopenedScope.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal(1L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'agent_profiles'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'work_executions'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'audit_entries'"));
    }

    private ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddApplicationFrameworkServices();
        services.AddSqlitePersistence(_database.Path);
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
