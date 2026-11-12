using System.Text.Json;
using Cylon.Infrastructure;
using Cylon.Application.WorkExecutions;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Cylon.Tests.Application.Persistence;

public sealed class ExecutionAttributionMigrationTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public async Task Migration_PreservesLegacyHistoryAndConstraints(int sourceVersion)
    {
        LoadFixture();
        if (sourceVersion == 7)
            SetExecutionSchemaToSeven();
        if (sourceVersion == 8)
        {
            SetReviewSchemaToEight();
            AddCallerExecutionClaims();
        }
        if (sourceVersion == 9)
        {
            SqliteDatabaseInitializer.Initialize(_database.Path);
            Sql("DROP INDEX IF EXISTS audit_entries_aggregate_sequence; PRAGMA user_version = 9");
        }
        Sql("UPDATE sqlite_sequence SET seq = 200 WHERE name = 'audit_entries'");
        var historyBefore = ReadHistory();

        SqliteDatabaseInitializer.Initialize(_database.Path);
        SqliteDatabaseInitializer.Initialize(_database.Path);

        Assert.Equal(11L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("""
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'index' AND name = 'audit_entries_aggregate_sequence'
            """));
        Assert.Equal(historyBefore, ReadHistory());
        Assert.Equal(200L, Sql("SELECT seq FROM sqlite_sequence WHERE name = 'audit_entries'"));
        Assert.Equal(4L, Sql("SELECT json_extract(payload, '$.Revision') FROM plans WHERE id = '10000000-0000-4000-8000-000000000001'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_reviews WHERE id = '40000000-0000-4000-8000-000000000001'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_executions') WHERE \"table\" = 'work_actors'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_executions') WHERE \"table\" = 'work_items'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews') WHERE \"table\" = 'work_executions'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews') WHERE \"table\" = 'work_items'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews') WHERE \"table\" = 'work_actors'"));
        Assert.Equal(0L, Sql("SELECT \"notnull\" FROM pragma_table_info('work_reviews') WHERE name = 'reviewer_id'"));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM pragma_index_list('work_executions') WHERE \"unique\" = 1"));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM pragma_index_list('work_reviews') WHERE \"unique\" = 1"));
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'work_executions'"));
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'work_reviews'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_check('work_executions')"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_check('work_reviews')"));
        Assert.Equal("12000000-0000-4000-8000-000000000003",
            Sql("SELECT executor_id FROM work_reviews WHERE id = '40000000-0000-4000-8000-000000000001'"));
        Assert.Equal("12000000-0000-4000-8000-000000000003",
            Sql("SELECT reviewer_id FROM work_reviews WHERE id = '40000000-0000-4000-8000-000000000001'"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM work_executions WHERE id = '30000000-0000-4000-8000-000000000001'"));
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_executions SET payload = '{}' WHERE id = '30000000-0000-4000-8000-000000000002'"));
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_reviews SET payload = '{}'"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM work_reviews"));
        Assert.Throws<SqliteException>(() => Sql("""
            INSERT OR REPLACE INTO work_reviews
            SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload FROM work_reviews
            """));
        if (sourceVersion == 8)
        {
            Assert.Equal("starter", Sql("""
                SELECT json_extract(payload, '$.StartAttribution.Label')
                FROM work_executions WHERE id = '30000000-0000-4000-8000-000000000001'
                """));
            Assert.Equal("completer", Sql("""
                SELECT json_extract(payload, '$.CompletionAttribution.Label')
                FROM work_executions WHERE id = '30000000-0000-4000-8000-000000000002'
                """));
            using var provider = new ServiceCollection()
                .AddSqlitePersistence(_database.Path)
                .BuildServiceProvider();
            using var scope = provider.CreateScope();
            var executions = scope.ServiceProvider.GetRequiredService<IWorkExecutionReadStore>();
            var active = Assert.Single((await executions.ReadForWorkItemAsync(
                Guid.Parse("20000000-0000-4000-8000-000000000001"))).Value!);
            Assert.Equal("starter", active.StartAttribution!.Label);
            Assert.Null(active.CompletionAttribution);
            var completed = Assert.Single((await executions.ReadForWorkItemAsync(
                Guid.Parse("20000000-0000-4000-8000-000000000002"))).Value!);
            Assert.Equal("starter", completed.StartAttribution!.Label);
            Assert.Equal("completer", completed.CompletionAttribution!.Label);
        }
    }

    [Fact]
    public void MigrationFailure_RollsBackSchemaAndRowsFromVersionSix()
    {
        LoadFixture();
        Sql("CREATE TABLE work_executions_attribution_upgrade (id TEXT)");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<SqliteException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(6L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());

        Sql("DROP TABLE work_executions_attribution_upgrade");
        SqliteDatabaseInitializer.Initialize(_database.Path);

        Assert.Equal(11L, Sql("PRAGMA user_version"));
        Assert.Equal(historyBefore, ReadHistory());
        Assert.Equal("legacy-knowledge-actor:unresolved", Sql("""
            SELECT actor FROM knowledge_revisions
            WHERE document_id = '60000000-0000-4000-8000-000000000001' AND revision = 1
            """));
    }

    [Fact]
    public void MigrationFailure_RollsBackReviewRebuildFromVersionEight()
    {
        LoadFixture();
        SetReviewSchemaToEight();
        Sql("CREATE TABLE work_reviews_caller_upgrade (id TEXT)");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<SqliteException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(8L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    public void AuditLookupIndexFailure_RollsBackSchemaVersionAndHistory(int sourceVersion)
    {
        LoadFixture();
        if (sourceVersion == 9)
        {
            SqliteDatabaseInitializer.Initialize(_database.Path);
            Sql("DROP INDEX IF EXISTS audit_entries_aggregate_sequence; PRAGMA user_version = 9");
        }
        Sql("CREATE TABLE audit_entries_aggregate_sequence (keep TEXT)");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<SqliteException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal((long)sourceVersion, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());

        Sql("DROP TABLE audit_entries_aggregate_sequence");
        SqliteDatabaseInitializer.Initialize(_database.Path);
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Assert.Equal(11L, Sql("PRAGMA user_version"));
        Assert.Equal(historyBefore, ReadHistory());
    }

    [Theory]
    [InlineData("DROP INDEX audit_entries_aggregate_sequence")]
    [InlineData("DROP INDEX audit_entries_aggregate_sequence; CREATE INDEX audit_entries_aggregate_sequence ON audit_entries(sequence)")]
    public void VersionEleven_RejectsMissingOrIncorrectAuditLookupIndex(string corruption)
    {
        LoadFixture();
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Sql(corruption);
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<InvalidOperationException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(11L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());
    }

    [Theory]
    [InlineData("DROP TABLE knowledge_import_previews")]
    [InlineData("DROP TABLE knowledge_import_provenance")]
    [InlineData("DROP TABLE knowledge_import_previews; CREATE TABLE knowledge_import_previews (submission_id TEXT)")]
    [InlineData("DROP TABLE knowledge_import_provenance; CREATE TABLE knowledge_import_provenance (document_id TEXT)")]
    [InlineData("DROP INDEX knowledge_import_provenance_document")]
    [InlineData("DROP INDEX knowledge_import_provenance_document; CREATE INDEX knowledge_import_provenance_document ON knowledge_import_provenance(submission_id, reference)")]
    public void VersionEleven_RejectsMissingOrIncorrectImportSchema(string corruption)
    {
        LoadFixture();
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Sql(corruption);
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<InvalidOperationException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(11L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());
    }

    [Theory]
    [InlineData("DROP TABLE knowledge_import_previews; CREATE TABLE knowledge_import_previews (submission_id TEXT)")]
    [InlineData("DROP TABLE knowledge_import_provenance; CREATE TABLE knowledge_import_provenance (document_id TEXT)")]
    public void VersionTen_RejectsMalformedImportTablesWithoutAdvancing(string corruption)
    {
        LoadFixture();
        SqliteDatabaseInitializer.Initialize(_database.Path);
        Sql(corruption);
        Sql("PRAGMA user_version = 10");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        var historyBefore = ReadHistory();

        Assert.Throws<InvalidOperationException>(() => SqliteDatabaseInitializer.Initialize(_database.Path));

        Assert.Equal(10L, Sql("PRAGMA user_version"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(historyBefore, ReadHistory());
    }

    private void LoadFixture() => Sql(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));

    private void SetExecutionSchemaToSeven()
    {
        SqliteDatabaseInitializer.Initialize(_database.Path);
        _database.RestoreLegacyExecutionSchema();
        _database.RestoreLegacyReviewSchema();
        DropImportSchema();
        Sql("DROP INDEX IF EXISTS audit_entries_aggregate_sequence; PRAGMA user_version = 7");
    }

    private void SetReviewSchemaToEight()
    {
        SqliteDatabaseInitializer.Initialize(_database.Path);
        _database.RestoreLegacyReviewSchema();
        DropImportSchema();
        Sql("DROP INDEX IF EXISTS audit_entries_aggregate_sequence; PRAGMA user_version = 8");
    }

    private void DropImportSchema() =>
        Sql("DROP TABLE IF EXISTS knowledge_import_provenance; DROP TABLE IF EXISTS knowledge_import_previews");

    private void AddCallerExecutionClaims()
    {
        Sql("""
            DROP TRIGGER executions_no_completed_update;
            UPDATE work_executions
            SET executor_id = NULL,
                payload = json_set(payload,
                    '$.ExecutorId', NULL,
                    '$.ExecutorKind', NULL,
                    '$.StartAttribution',
                        json('{"Kind":20,"Label":"starter","Source":10}'),
                    '$.CompletionAttribution', NULL)
            WHERE id = '30000000-0000-4000-8000-000000000001';
            UPDATE work_executions
            SET executor_id = NULL,
                payload = json_set(payload,
                    '$.ExecutorId', NULL,
                    '$.ExecutorKind', NULL,
                    '$.StartAttribution',
                        json('{"Kind":20,"Label":"starter","Source":10}'),
                    '$.CompletionAttribution',
                        json('{"Kind":10,"Label":"completer","Source":10}'))
            WHERE id = '30000000-0000-4000-8000-000000000002';
            CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
            WHEN OLD.completed = 1
            BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END;
            """);
    }

    private string[] ReadHistory()
    {
        string[] tables =
            ["plans", "work_items", "work_executions", "work_reviews", "knowledge_documents", "knowledge_revisions"];
        var rows = new List<string>();
        foreach (var table in tables)
        {
            using var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(table + JsonSerializer.Serialize(values));
            }
        }

        using (var connection = new SqliteConnection($"Data Source={_database.Path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                       occurred_at, event_type, schema_version, payload
                FROM audit_entries ORDER BY sequence
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add("audit_entries" + JsonSerializer.Serialize(values));
            }
        }

        return rows.ToArray();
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
