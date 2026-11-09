using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path == ":memory:")
            throw new ArgumentException("A file-backed SQLite database is required.", nameof(path));

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 30
        }.ToString();

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version == 0)
        {
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'";
            if (Convert.ToInt32(command.ExecuteScalar()) != 0)
                throw new InvalidOperationException("An existing SQLite database must have schema version metadata.");
            command.CommandText = """
                CREATE TABLE work_items (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL,
                    payload TEXT NOT NULL
                );
                CREATE TABLE work_item_dependencies (
                    work_item_id TEXT NOT NULL REFERENCES work_items(id) ON DELETE CASCADE,
                    dependency_id TEXT NOT NULL REFERENCES work_items(id),
                    PRIMARY KEY (work_item_id, dependency_id)
                );
                CREATE TABLE audit_entries (
                    sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                    entry_id TEXT NOT NULL UNIQUE,
                    aggregate_type TEXT NOT NULL,
                    aggregate_id TEXT NOT NULL,
                    aggregate_version INTEGER NOT NULL,
                    actor_id TEXT NOT NULL,
                    occurred_at TEXT NOT NULL,
                    event_type TEXT NOT NULL,
                    schema_version INTEGER NOT NULL,
                    payload TEXT NOT NULL
                );
                CREATE TRIGGER audit_entries_no_update BEFORE UPDATE ON audit_entries
                BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
                CREATE TRIGGER audit_entries_no_delete BEFORE DELETE ON audit_entries
                BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
                CREATE TRIGGER audit_entries_no_replace BEFORE INSERT ON audit_entries
                WHEN EXISTS (SELECT 1 FROM audit_entries WHERE entry_id = NEW.entry_id OR sequence = NEW.sequence)
                BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
            version = 1;
        }
        if (version == 1)
        {
            command.CommandText = """
                CREATE TABLE agent_profiles (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL,
                    payload TEXT NOT NULL
                );
                CREATE TABLE work_actors (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL,
                    profile_id TEXT REFERENCES agent_profiles(id),
                    payload TEXT NOT NULL
                );
                CREATE TABLE work_executions (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL,
                    work_item_id TEXT NOT NULL REFERENCES work_items(id),
                    executor_id TEXT NOT NULL REFERENCES work_actors(id),
                    attempt_number INTEGER NOT NULL,
                    completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
                    payload TEXT NOT NULL,
                    UNIQUE (work_item_id, attempt_number)
                );
                CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
                WHEN OLD.completed = 1
                BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END;
                CREATE TRIGGER executions_no_delete BEFORE DELETE ON work_executions
                BEGIN SELECT RAISE(ABORT, 'Executions cannot be deleted'); END;
                CREATE TRIGGER executions_no_replace BEFORE INSERT ON work_executions
                WHEN EXISTS (SELECT 1 FROM work_executions WHERE id = NEW.id
                    OR (work_item_id = NEW.work_item_id AND attempt_number = NEW.attempt_number))
                BEGIN SELECT RAISE(ABORT, 'Executions cannot be replaced'); END;
                PRAGMA user_version = 2;
                """;
            command.ExecuteNonQuery();
        }
        else if (version != 2)
            throw new InvalidOperationException($"Unsupported SQLite schema version: {version}.");
        transaction.Commit();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
