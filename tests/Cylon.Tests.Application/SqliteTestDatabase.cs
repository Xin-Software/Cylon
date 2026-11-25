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

    public void RestoreLegacyExecutionSchema()
    {
        using var connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = OFF";
        command.ExecuteNonQuery();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            DROP TRIGGER executions_no_completed_update;
            DROP TRIGGER executions_no_delete;
            DROP TRIGGER executions_no_replace;
            CREATE TABLE work_executions_legacy_copy AS
                SELECT id, version, work_item_id, executor_id, attempt_number, completed, payload
                FROM work_executions;
            DROP TABLE work_executions;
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
            INSERT INTO work_executions
                SELECT id, version, work_item_id, executor_id, attempt_number, completed, payload
                FROM work_executions_legacy_copy;
            DROP TABLE work_executions_legacy_copy;
            CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
            WHEN OLD.completed = 1
            BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END;
            CREATE TRIGGER executions_no_delete BEFORE DELETE ON work_executions
            BEGIN SELECT RAISE(ABORT, 'Executions cannot be deleted'); END;
            CREATE TRIGGER executions_no_replace BEFORE INSERT ON work_executions
            WHEN EXISTS (SELECT 1 FROM work_executions WHERE id = NEW.id
                OR (work_item_id = NEW.work_item_id AND attempt_number = NEW.attempt_number))
            BEGIN SELECT RAISE(ABORT, 'Executions cannot be replaced'); END;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void RestoreLegacyReviewSchema()
    {
        using var connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = OFF";
        command.ExecuteNonQuery();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE work_reviews_legacy_copy AS
                SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload
                FROM work_reviews;
            DROP TABLE work_reviews;
            CREATE TABLE work_reviews (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL CHECK (version = 1),
                work_item_id TEXT NOT NULL REFERENCES work_items(id),
                execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
                executor_id TEXT NOT NULL REFERENCES work_actors(id),
                reviewer_id TEXT NOT NULL REFERENCES work_actors(id),
                payload TEXT NOT NULL
            );
            INSERT INTO work_reviews
                (id, version, work_item_id, execution_id, executor_id, reviewer_id, payload)
            SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload
            FROM work_reviews_legacy_copy;
            DROP TABLE work_reviews_legacy_copy;
            CREATE TRIGGER reviews_no_update BEFORE UPDATE ON work_reviews
            BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
            CREATE TRIGGER reviews_no_delete BEFORE DELETE ON work_reviews
            BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
            CREATE TRIGGER reviews_no_replace BEFORE INSERT ON work_reviews
            WHEN EXISTS (SELECT 1 FROM work_reviews WHERE id = NEW.id OR execution_id = NEW.execution_id)
            BEGIN SELECT RAISE(ABORT, 'Reviews cannot be replaced'); END;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void RestoreLegacyKnowledgeTables(int version)
    {
        using var connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = OFF";
        command.ExecuteNonQuery();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            DROP TABLE knowledge_reviews;
            DROP TABLE work_item_retrospectives;
            DROP TABLE knowledge_revision_sources;
            DROP TABLE knowledge_revision_tags;
            DROP TABLE knowledge_document_sources;
            DROP TABLE knowledge_document_tags;
            DROP TABLE knowledge_sources;
            DROP TABLE knowledge_tags;
            DROP TABLE knowledge_types;
            DROP TABLE knowledge_documents_fts;
            DROP TABLE knowledge_revisions;
            DROP TABLE knowledge_documents;
            CREATE TABLE knowledge_documents (
                id TEXT PRIMARY KEY NOT NULL,
                reference TEXT NOT NULL UNIQUE,
                kind TEXT NOT NULL,
                markdown TEXT NOT NULL,
                metadata TEXT NOT NULL,
                raw_frontmatter TEXT NOT NULL,
                concept_type TEXT,
                lifecycle TEXT NOT NULL,
                revision INTEGER NOT NULL CHECK (revision > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT,
                content_hash TEXT NOT NULL,
                owner TEXT NOT NULL CHECK (owner IN ('concept', 'source')),
                embedding_state TEXT NOT NULL
            );
            CREATE TABLE knowledge_revisions (
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                revision INTEGER NOT NULL CHECK (revision > 0),
                reference TEXT NOT NULL,
                markdown TEXT NOT NULL,
                metadata TEXT NOT NULL,
                raw_frontmatter TEXT NOT NULL,
                concept_type TEXT,
                lifecycle TEXT NOT NULL,
                content_hash TEXT NOT NULL,
                actor TEXT NOT NULL,
                changed_at TEXT NOT NULL,
                operation TEXT NOT NULL,
                PRIMARY KEY (document_id, revision)
            );
            CREATE VIRTUAL TABLE knowledge_documents_fts USING fts5(
                document_id UNINDEXED, reference, title, description, tags, content, metadata
            );
            INSERT INTO knowledge_documents
                (id, reference, kind, markdown, metadata, raw_frontmatter, concept_type, lifecycle, revision,
                 created_at, updated_at, content_hash, owner, embedding_state)
            VALUES
                ('knowledge-1', 'concept:discarded', 'concept', '# Discarded', '{"old":true}', '',
                 'guidance', 'stable', 1, '2026-01-01', NULL, 'hash-1', 'concept', 'pending');
            INSERT INTO knowledge_revisions
                (document_id, revision, reference, markdown, metadata, raw_frontmatter, concept_type, lifecycle,
                 content_hash, actor, changed_at, operation)
            VALUES
                ('knowledge-1', 1, 'concept:discarded', '# Discarded', '{"old":true}', '',
                 'guidance', 'stable', 'hash-1', 'unknown', '2026-01-01', 'created');
            """;
        command.ExecuteNonQuery();
        if (version == 4)
        {
            command.CommandText = "DROP TABLE knowledge_edge_history";
            command.ExecuteNonQuery();
        }
        command.CommandText = $"PRAGMA user_version = {version}";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
            File.Delete(Path + suffix);
    }
}
