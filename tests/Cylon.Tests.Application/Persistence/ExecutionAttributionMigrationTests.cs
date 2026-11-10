using System.Text.Json;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Cylon.Tests.Application.Persistence;

public sealed class ExecutionAttributionMigrationTests : IDisposable
{
    private readonly SqliteTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void Migration_PreservesLegacyHistoryAndConstraints(int sourceVersion)
    {
        LoadFixture();
        if (sourceVersion == 7)
            SetExecutionSchemaToSeven();
        Sql("UPDATE sqlite_sequence SET seq = 200 WHERE name = 'audit_entries'");
        var historyBefore = ReadHistory();

        SqliteDatabaseInitializer.Initialize(_database.Path);
        SqliteDatabaseInitializer.Initialize(_database.Path);

        Assert.Equal(8L, Sql("PRAGMA user_version"));
        Assert.Equal(historyBefore, ReadHistory());
        Assert.Equal(200L, Sql("SELECT seq FROM sqlite_sequence WHERE name = 'audit_entries'"));
        Assert.Equal(4L, Sql("SELECT json_extract(payload, '$.Revision') FROM plans WHERE id = '10000000-0000-4000-8000-000000000001'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM work_reviews WHERE id = '40000000-0000-4000-8000-000000000001'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM work_actors"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_executions') WHERE \"table\" = 'work_actors'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_executions') WHERE \"table\" = 'work_items'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_list('work_reviews') WHERE \"table\" = 'work_executions'"));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM pragma_index_list('work_executions') WHERE \"unique\" = 1"));
        Assert.Equal(2L, Sql("SELECT COUNT(*) FROM pragma_index_list('work_reviews') WHERE \"unique\" = 1"));
        Assert.Equal(3L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'work_executions'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM pragma_foreign_key_check('work_executions')"));
        Assert.Throws<SqliteException>(() => Sql("DELETE FROM work_executions WHERE id = '30000000-0000-4000-8000-000000000001'"));
        Assert.Throws<SqliteException>(() => Sql("UPDATE work_executions SET payload = '{}' WHERE id = '30000000-0000-4000-8000-000000000002'"));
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
    }

    private void LoadFixture() => Sql(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql")));

    private void SetExecutionSchemaToSeven()
    {
        SqliteDatabaseInitializer.Initialize(_database.Path);
        _database.RestoreLegacyExecutionSchema();
        Sql("PRAGMA user_version = 7");
    }

    private string[] ReadHistory()
    {
        string[] tables = ["plans", "work_items", "work_executions", "work_reviews"];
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
