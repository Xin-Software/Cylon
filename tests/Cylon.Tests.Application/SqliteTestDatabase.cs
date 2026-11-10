using Microsoft.Data.Sqlite;

namespace Cylon.Tests.Application;

internal sealed class SqliteTestDatabase : IDisposable
{
    public string Path { get; }

    public SqliteTestDatabase()
    {
        Path = System.IO.Path.Combine(AppContext.BaseDirectory, $"cylon-test-{Guid.NewGuid():N}.sqlite");
        using var file = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public void RestoreLegacyAuditSchema()
    {
        var fixture = File.ReadAllText(System.IO.Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "LegacyAttribution.sql"));
        var start = fixture.IndexOf("CREATE TABLE audit_entries (", StringComparison.Ordinal);
        var end = fixture.IndexOf("CREATE TABLE agent_profiles (", start, StringComparison.Ordinal);
        using var connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DROP TRIGGER audit_entries_no_update;
            DROP TRIGGER audit_entries_no_delete;
            DROP TRIGGER audit_entries_no_replace;
            ALTER TABLE audit_entries RENAME TO attributed_audit_entries;
            """ + fixture[start..end] + """
            INSERT INTO audit_entries
                (sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                 occurred_at, event_type, schema_version, payload)
            SELECT sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                   occurred_at, event_type, schema_version, payload
            FROM attributed_audit_entries;
            DROP TABLE attributed_audit_entries;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
            File.Delete(Path + suffix);
    }
}
