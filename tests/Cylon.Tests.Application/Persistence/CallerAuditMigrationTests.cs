using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;

namespace Cylon.Tests.Application.Persistence;

public sealed class CallerAuditMigrationTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(6, "DROP TRIGGER audit_entries_no_delete")]
    [InlineData(6, "ALTER TABLE audit_entries DROP COLUMN actor_id")]
    [InlineData(7, "ALTER TABLE audit_entries DROP COLUMN attribution")]
    [InlineData(7, "DROP TRIGGER audit_entries_no_update; CREATE TRIGGER audit_entries_no_update BEFORE UPDATE ON audit_entries BEGIN SELECT 1; END")]
    public void Initialization_InvalidAuditSchema_RejectsWithoutChangingSchemaOrRows(int version, string corruption)
    {
        LoadFixture();
        if (version == 7)
            SqliteDatabaseInitializer.Initialize(_database.Path);
        Sql(corruption);
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var auditBefore = Sql("SELECT group_concat(payload) FROM audit_entries");

        Assert.Throws<InvalidOperationException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(version == 7 ? 13L : 6L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(auditBefore, Sql("SELECT group_concat(payload) FROM audit_entries"));
    }

    [Fact]
    public void Migration_NameCollision_PreservesLegacySchemaAndRows()
    {
        LoadFixture();
        Sql("CREATE TABLE legacy_audit_entries (keep TEXT)");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var auditBefore = Sql("SELECT group_concat(payload) FROM audit_entries");

        Assert.Throws<SqliteException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(6L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(auditBefore, Sql("SELECT group_concat(payload) FROM audit_entries"));
    }

    [Fact]
    public async Task Migration_PreservesSequenceHighWaterMark_AndAppendOnlyGuardsForCallerEntries()
    {
        LoadFixture();
        Sql("UPDATE sqlite_sequence SET seq = 200 WHERE name = 'audit_entries'");
        SqliteDatabaseInitializer.Initialize(_database.Path);
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var context = MutationContext.ForCaller(
            CallerAttribution.CreateCaller(AttributionKind.Human, null).Value!, now);
        using (var provider = new ServiceCollection()
            .AddApplicationFrameworkServices()
            .AddSqlitePersistence(_database.Path)
            .BuildServiceProvider())
        using (var scope = provider.CreateScope())
        {
            var handler = new AuditEventHandler(scope.ServiceProvider.GetRequiredService<IAuditLog>());
            Assert.True((await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                ct => handler.HandleAsync(new CallerEvent(Guid.NewGuid(), context), ct))).IsSuccess);
        }

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(201L, Sql("SELECT MAX(sequence) FROM audit_entries"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM audit_entries WHERE sequence <= 200 AND attribution IS NOT NULL"));
        Assert.Throws<SqliteException>(() => Sql("UPDATE audit_entries SET attribution = '{}' WHERE sequence = 201"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM audit_entries WHERE sequence = 201"));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO audit_entries
                (sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                 occurred_at, event_type, schema_version, payload, attribution)
            SELECT sequence, 'replacement', aggregate_type, aggregate_id, aggregate_version, actor_id,
                   occurred_at, event_type, schema_version, payload, attribution
            FROM audit_entries WHERE sequence = 201
            """));
        Assert.Equal(4L, Sql("SELECT COUNT(*) FROM audit_entries"));
    }

    private void LoadFixture() => Sql(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));

    private object? Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private sealed record CallerEvent : WorkDomainEvent
    {
        public CallerEvent(Guid id, MutationContext context)
            : base(id, "WorkItem", context, 1) { }
    }
}
