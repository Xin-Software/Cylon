using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(string path, bool workspaceKnowledge = false)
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
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar());
        var foreignKeysDisabled = version < 9;
        if (foreignKeysDisabled)
        {
            // SQLite requires foreign-key enforcement to be off while migrations rebuild snapshot tables.
            command.CommandText = "PRAGMA foreign_keys = OFF";
            command.ExecuteNonQuery();
        }
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        // Another initializer can finish while this connection waits for the writer.
        command.CommandText = "PRAGMA user_version";
        version = Convert.ToInt32(command.ExecuteScalar());
        var newSharedDatabase = workspaceKnowledge && version == 0;
        if (version is 7 or 8 && HasTable(command, "knowledge_import_previews"))
        {
            ValidateSchema(command, 6);
            version = 6;
        }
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
            ValidateSchema(command, 1);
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
            version = 2;
        }
        if (version == 2)
        {
            ValidateSchema(command, 2);
            if (HasTable(command, "work_reviews"))
                throw new InvalidOperationException("SQLite schema version 2 contains an unexpected work_reviews table.");
            command.CommandText = """
                CREATE TABLE work_reviews (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL CHECK (version = 1),
                    work_item_id TEXT NOT NULL REFERENCES work_items(id),
                    execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
                    executor_id TEXT NOT NULL REFERENCES work_actors(id),
                    reviewer_id TEXT NOT NULL REFERENCES work_actors(id),
                    payload TEXT NOT NULL
                );
                CREATE TRIGGER reviews_no_update BEFORE UPDATE ON work_reviews
                BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
                CREATE TRIGGER reviews_no_delete BEFORE DELETE ON work_reviews
                BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
                CREATE TRIGGER reviews_no_replace BEFORE INSERT ON work_reviews
                WHEN EXISTS (SELECT 1 FROM work_reviews WHERE id = NEW.id OR execution_id = NEW.execution_id)
                BEGIN SELECT RAISE(ABORT, 'Reviews cannot be replaced'); END;
                PRAGMA user_version = 3;
                """;
            command.ExecuteNonQuery();
            version = 3;
        }
        if (version == 3)
        {
            ValidateSchema(command, 3);
            command.CommandText = KnowledgeSchemaSql + PlanSchemaSql + "PRAGMA user_version = 4;";
            command.ExecuteNonQuery();
            version = 4;
        }
        if (version == 4)
        {
            ValidateSchema(command, 4);
            if (!HasTable(command, "knowledge_documents"))
            {
                command.CommandText = KnowledgeSchemaSql;
                command.ExecuteNonQuery();
            }
            if (!HasTable(command, "plans"))
            {
                command.CommandText = PlanSchemaSql;
                command.ExecuteNonQuery();
            }
            command.CommandText = """
                CREATE TABLE knowledge_edge_history (
                    history_id INTEGER PRIMARY KEY AUTOINCREMENT,
                    edge_id TEXT NOT NULL,
                    from_ref TEXT NOT NULL,
                    to_ref TEXT NOT NULL,
                    relation TEXT NOT NULL,
                    origin TEXT NOT NULL,
                    evidence_ref TEXT NOT NULL,
                    evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
                    evidence_location TEXT,
                    context TEXT NOT NULL,
                    anchor TEXT,
                    original_target TEXT,
                    resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
                    created_at TEXT NOT NULL,
                    archived_at TEXT NOT NULL
                );
                CREATE INDEX knowledge_edge_history_evidence
                    ON knowledge_edge_history(evidence_ref, evidence_revision);
                PRAGMA user_version = 5;
                """;
            command.ExecuteNonQuery();
            version = 5;
        }
        if (version == 5)
        {
            ValidateSchema(command, 5);
            if (!HasTable(command, "plans"))
            {
                command.CommandText = PlanSchemaSql;
                command.ExecuteNonQuery();
            }
            command.CommandText = "PRAGMA user_version = 6;";
            command.ExecuteNonQuery();
            version = 6;
        }
        if (version == 6)
        {
            ValidateSchema(command, 6);
            command.CommandText = "ALTER TABLE audit_entries RENAME TO legacy_audit_entries;";
            command.ExecuteNonQuery();
            command.CommandText = ExpectedTableSql("audit_entries", 7);
            command.ExecuteNonQuery();
            command.CommandText = """
                INSERT INTO audit_entries
                    (sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                     occurred_at, event_type, schema_version, payload)
                SELECT sequence, entry_id, aggregate_type, aggregate_id, aggregate_version, actor_id,
                       occurred_at, event_type, schema_version, payload
                FROM legacy_audit_entries ORDER BY sequence;
                UPDATE sqlite_sequence SET seq = MAX(seq,
                    COALESCE((SELECT seq FROM sqlite_sequence WHERE name = 'legacy_audit_entries'), 0))
                WHERE name = 'audit_entries';
                DROP TABLE legacy_audit_entries;
                """;
            command.ExecuteNonQuery();
            foreach (var trigger in new[] { "audit_entries_no_update", "audit_entries_no_delete", "audit_entries_no_replace" })
            {
                command.CommandText = ExpectedTriggerSql(trigger);
                command.ExecuteNonQuery();
            }
            command.CommandText = "PRAGMA user_version = 7;";
            command.ExecuteNonQuery();
            version = 7;
        }
        if (version == 7)
        {
            ValidateSchema(command, 7);
            command.CommandText = """
                CREATE TABLE work_executions_attribution_upgrade AS
                    SELECT id, version, work_item_id, executor_id, attempt_number, completed, payload
                    FROM work_executions;
                DROP TABLE work_executions;
                CREATE TABLE work_executions (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL,
                    work_item_id TEXT NOT NULL REFERENCES work_items(id),
                    executor_id TEXT,
                    attempt_number INTEGER NOT NULL,
                    completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
                    payload TEXT NOT NULL,
                    UNIQUE (work_item_id, attempt_number)
                );
                INSERT INTO work_executions
                    (id, version, work_item_id, executor_id, attempt_number, completed, payload)
                SELECT id, version, work_item_id, executor_id, attempt_number, completed, payload
                FROM work_executions_attribution_upgrade;
                DROP TABLE work_executions_attribution_upgrade;
                CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
                WHEN OLD.completed = 1
                BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END;
                CREATE TRIGGER executions_no_delete BEFORE DELETE ON work_executions
                BEGIN SELECT RAISE(ABORT, 'Executions cannot be deleted'); END;
                CREATE TRIGGER executions_no_replace BEFORE INSERT ON work_executions
                WHEN EXISTS (SELECT 1 FROM work_executions WHERE id = NEW.id
                    OR (work_item_id = NEW.work_item_id AND attempt_number = NEW.attempt_number))
                BEGIN SELECT RAISE(ABORT, 'Executions cannot be replaced'); END;
                PRAGMA user_version = 8;
                """;
            command.ExecuteNonQuery();
            version = 8;
        }
        if (version == 8)
        {
            ValidateSchema(command, 8);
            command.CommandText = """
                CREATE TABLE work_reviews_caller_upgrade AS
                    SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload
                    FROM work_reviews;
                DROP TABLE work_reviews;
                CREATE TABLE work_reviews (
                    id TEXT PRIMARY KEY NOT NULL,
                    version INTEGER NOT NULL CHECK (version = 1),
                    work_item_id TEXT NOT NULL REFERENCES work_items(id),
                    execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
                    executor_id TEXT,
                    reviewer_id TEXT,
                    payload TEXT NOT NULL
                );
                INSERT INTO work_reviews
                    (id, version, work_item_id, execution_id, executor_id, reviewer_id, payload)
                SELECT id, version, work_item_id, execution_id, executor_id, reviewer_id, payload
                FROM work_reviews_caller_upgrade;
                DROP TABLE work_reviews_caller_upgrade;
                CREATE TRIGGER reviews_no_update BEFORE UPDATE ON work_reviews
                BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
                CREATE TRIGGER reviews_no_delete BEFORE DELETE ON work_reviews
                BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END;
                CREATE TRIGGER reviews_no_replace BEFORE INSERT ON work_reviews
                WHEN EXISTS (SELECT 1 FROM work_reviews WHERE id = NEW.id OR execution_id = NEW.execution_id)
                BEGIN SELECT RAISE(ABORT, 'Reviews cannot be replaced'); END;
                PRAGMA user_version = 9;
                """;
            command.ExecuteNonQuery();
            version = 9;
        }
        if (version == 9)
        {
            ValidateSchema(command, 9);
            command.CommandText = AuditAggregateIndexSql;
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 10;";
            command.ExecuteNonQuery();
            version = 10;
        }
        if (version == 10)
        {
            ValidateSchema(command, 10);
            if (!HasTable(command, "knowledge_import_previews"))
            {
                command.CommandText = ExpectedTableSql("knowledge_import_previews", 11);
                command.ExecuteNonQuery();
            }
            if (!HasTable(command, "knowledge_import_provenance"))
            {
                command.CommandText = ExpectedTableSql("knowledge_import_provenance", 11);
                command.ExecuteNonQuery();
            }
            command.CommandText = "CREATE INDEX IF NOT EXISTS knowledge_import_provenance_document ON knowledge_import_provenance(document_id);";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 11;";
            command.ExecuteNonQuery();
            version = 11;
        }
        if (version == 11)
        {
            ValidateSchema(command, 11);
            command.CommandText = """
                DROP TABLE knowledge_import_provenance;
                DROP TABLE knowledge_import_previews;
                PRAGMA user_version = 12;
                """;
            command.ExecuteNonQuery();
            version = 12;
        }
        if (version == 12)
        {
            ValidateSchema(command, 12);
            command.CommandText = """
                DROP TABLE knowledge_indexing_jobs;
                DROP TABLE knowledge_embeddings;
                DROP TABLE knowledge_source_documents;
                DROP TABLE knowledge_aliases;
                DROP TABLE knowledge_revisions;
                DROP TABLE knowledge_edge_history;
                DROP TABLE knowledge_edges;
                DROP TABLE knowledge_changes;
                DROP TABLE knowledge_corpus_meta;
                DROP TABLE knowledge_documents_fts;
                DROP TABLE knowledge_documents;
                """ + StructuredKnowledgeSchemaSql + "; PRAGMA user_version = 13;";
            command.ExecuteNonQuery();
            version = 13;
        }
        if (version == 13)
        {
            ValidateSchema(command, 13);
            command.CommandText = ExpectedTableSql("knowledge_reviews", 14) + ";"
                + "CREATE INDEX knowledge_reviews_document_sequence ON knowledge_reviews(document_id, change_sequence);"
                + ExpectedTriggerSql("knowledge_reviews_no_update") + ";"
                + ExpectedTriggerSql("knowledge_reviews_no_delete") + ";"
                + ExpectedTriggerSql("knowledge_reviews_no_replace") + ";"
                + "PRAGMA user_version = 14;";
            command.ExecuteNonQuery();
            version = 14;
        }
        else if (version is not (14 or 15 or 16))
            throw new InvalidOperationException($"Unsupported SQLite schema version: {version}.");
        if (newSharedDatabase)
        {
            RetireLegacyKnowledge(command);
            version = 15;
        }
        if (version is 14 or 15)
        {
            ValidateSchema(command, version);
            command.CommandText = ExpectedTableSql("work_item_retrospectives", 16) + "; PRAGMA user_version = 16;";
            command.ExecuteNonQuery();
            version = 16;
        }
        ValidateSchema(command, version);
        if (foreignKeysDisabled)
        {
            command.CommandText = """
                SELECT (SELECT COUNT(*) FROM pragma_foreign_key_check('work_executions'))
                    + (SELECT COUNT(*) FROM pragma_foreign_key_check('work_reviews'))
                """;
            if (Convert.ToInt64(command.ExecuteScalar()) != 0)
                throw new InvalidOperationException("The migrated execution or review schema contains invalid references.");
        }
        transaction.Commit();
        if (foreignKeysDisabled)
        {
            command.Transaction = null;
            command.CommandText = "PRAGMA foreign_keys = ON";
            command.ExecuteNonQuery();
        }
        using var journalModeCommand = connection.CreateCommand();
        journalModeCommand.CommandText = "PRAGMA journal_mode = WAL";
        var journalMode = Convert.ToString(journalModeCommand.ExecuteScalar());
        if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The SQLite database must use WAL mode.");
    }

    internal static void RetireLegacyKnowledge(SqliteCommand command)
    {
        // Drop dependents before their referenced tables. Preserve the shared append-only audit trail.
        var hasRetrospectives = HasTable(command, "work_item_retrospectives");
        ValidateSchema(command, hasRetrospectives ? 16 : 14);
        command.CommandText = "DROP TABLE knowledge_reviews;" + string.Join(";", StructuredKnowledgeTables
            .Reverse().Select(name => $"DROP TABLE {name}"));
        if (!hasRetrospectives)
            command.CommandText += "; PRAGMA user_version = 15;";
        command.ExecuteNonQuery();
    }

    internal string ConnectionString => _connectionString;

    private static void ValidateSchema(SqliteCommand command, int version)
    {
        List<string> tables = ["work_items", "work_item_dependencies", "audit_entries"];
        List<(string Table, string Name)> triggers =
        [
            ("audit_entries", "audit_entries_no_update"),
            ("audit_entries", "audit_entries_no_delete"),
            ("audit_entries", "audit_entries_no_replace")
        ];
        if (version >= 2)
        {
            tables.AddRange(["agent_profiles", "work_actors", "work_executions"]);
            triggers.AddRange([
                ("work_executions", "executions_no_completed_update"),
                ("work_executions", "executions_no_delete"),
                ("work_executions", "executions_no_replace")
            ]);
        }
        if (version >= 3)
        {
            tables.Add("work_reviews");
            triggers.AddRange([
                ("work_reviews", "reviews_no_update"),
                ("work_reviews", "reviews_no_delete"),
                ("work_reviews", "reviews_no_replace")
            ]);
        }
        var hasLegacyKnowledge = version == 16 && HasTable(command, "knowledge_documents");
        if (version == 16)
            tables.Add("work_item_retrospectives");
        if (version == 15 || (version == 16 && !hasLegacyKnowledge))
            tables.Add("plans");
        if (version is >= 4 and <= 14 || hasLegacyKnowledge)
        {
            var hasKnowledgeSchema = HasTable(command, "knowledge_documents");
            var hasPlansSchema = HasTable(command, "plans");
            if (version == 4 && !hasKnowledgeSchema && !hasPlansSchema)
                throw new InvalidOperationException("SQLite schema version 4 has no recognized feature schema.");
            if (version >= 5 || hasKnowledgeSchema)
            {
                tables.AddRange([
                    "knowledge_documents",
                    "knowledge_revisions",
                    "knowledge_edges",
                    "knowledge_source_documents",
                    "knowledge_aliases",
                    "knowledge_embeddings",
                    "knowledge_indexing_jobs",
                    "knowledge_changes",
                    "knowledge_corpus_meta",
                    "knowledge_documents_fts"
                ]);
            }
            if (version >= 13)
            {
                tables.AddRange([
                    "knowledge_types",
                    "knowledge_tags",
                    "knowledge_document_tags",
                    "knowledge_sources",
                    "knowledge_document_sources",
                    "knowledge_revision_tags",
                    "knowledge_revision_sources"
                ]);
            }
            if (version >= 5)
                tables.Add("knowledge_edge_history");
            if (version >= 6 || hasPlansSchema)
                tables.Add("plans");
        }
        if (version == 11)
            tables.AddRange(["knowledge_import_previews", "knowledge_import_provenance"]);
        if (version == 14 || hasLegacyKnowledge)
        {
            tables.Add("knowledge_reviews");
            triggers.AddRange([
                ("knowledge_reviews", "knowledge_reviews_no_update"),
                ("knowledge_reviews", "knowledge_reviews_no_delete"),
                ("knowledge_reviews", "knowledge_reviews_no_replace")
            ]);
        }
        foreach (var table in tables)
        {
            command.Parameters.Clear();
            command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $table";
            command.Parameters.AddWithValue("$table", table);
            if (command.ExecuteScalar() is not string definition
                || NormalizeSql(definition) != NormalizeSql(ExpectedTableSql(table, version)))
                throw new InvalidOperationException($"SQLite schema version {version} has an invalid table definition for {table}.");
        }
        foreach (var trigger in triggers)
        {
            command.Parameters.Clear();
            command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = $name AND tbl_name = $table";
            command.Parameters.AddWithValue("$name", trigger.Name);
            command.Parameters.AddWithValue("$table", trigger.Table);
            if (command.ExecuteScalar() is not string definition
                || NormalizeSql(definition) != NormalizeSql(ExpectedTriggerSql(trigger.Name)))
                throw new InvalidOperationException($"SQLite schema version {version} has an invalid safety trigger {trigger.Name}.");
        }
        if (version >= 10)
        {
            command.Parameters.Clear();
            command.CommandText = """
                SELECT sql FROM sqlite_master
                WHERE type = 'index' AND name = 'audit_entries_aggregate_sequence' AND tbl_name = 'audit_entries'
                """;
            if (command.ExecuteScalar() is not string definition
                || NormalizeSql(definition) != NormalizeSql(AuditAggregateIndexSql))
                throw new InvalidOperationException($"SQLite schema version {version} has an invalid audit aggregate index.");
        }
        if (version == 11)
        {
            command.Parameters.Clear();
            command.CommandText = """
                SELECT sql FROM sqlite_master
                WHERE type = 'index' AND name = 'knowledge_import_provenance_document'
                    AND tbl_name = 'knowledge_import_provenance'
                """;
            if (command.ExecuteScalar() is not string definition
                || NormalizeSql(definition) != NormalizeSql(KnowledgeImportProvenanceIndexSql))
                throw new InvalidOperationException($"SQLite schema version {version} has an invalid knowledge import provenance index.");
        }
        command.Parameters.Clear();
    }

    private static string ExpectedTableSql(string name, int version) => name switch
    {
        "work_item_retrospectives" => """
            CREATE TABLE work_item_retrospectives (
                work_item_id TEXT PRIMARY KEY NOT NULL REFERENCES work_items(id),
                payload TEXT NOT NULL
            )
            """,
        "knowledge_import_previews" => """
            CREATE TABLE knowledge_import_previews (
                submission_id TEXT PRIMARY KEY NOT NULL,
                fingerprint TEXT NOT NULL,
                preview TEXT NOT NULL,
                baseline TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                payload TEXT,
                payload_bytes INTEGER NOT NULL CHECK (payload_bytes >= 0)
            )
            """,
        "knowledge_import_provenance" => """
            CREATE TABLE knowledge_import_provenance (
                submission_id TEXT NOT NULL REFERENCES knowledge_import_previews(submission_id),
                reference TEXT NOT NULL,
                path TEXT NOT NULL,
                content_hash TEXT NOT NULL,
                bundle_root TEXT NOT NULL,
                submitted_by TEXT NOT NULL,
                submitted_at TEXT NOT NULL,
                document_id TEXT REFERENCES knowledge_documents(id),
                imported_at TEXT,
                PRIMARY KEY (submission_id, reference)
            )
            """,
        "work_items" => """
            CREATE TABLE work_items (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                payload TEXT NOT NULL
            )
            """,
        "work_item_dependencies" => """
            CREATE TABLE work_item_dependencies (
                work_item_id TEXT NOT NULL REFERENCES work_items(id) ON DELETE CASCADE,
                dependency_id TEXT NOT NULL REFERENCES work_items(id),
                PRIMARY KEY (work_item_id, dependency_id)
            )
            """,
        "audit_entries" when version >= 7 => """
            CREATE TABLE audit_entries (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                entry_id TEXT NOT NULL UNIQUE,
                aggregate_type TEXT NOT NULL,
                aggregate_id TEXT NOT NULL,
                aggregate_version INTEGER NOT NULL,
                actor_id TEXT,
                occurred_at TEXT NOT NULL,
                event_type TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                payload TEXT NOT NULL,
                attribution TEXT
            )
            """,
        "audit_entries" => """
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
            )
            """,
        "agent_profiles" => """
            CREATE TABLE agent_profiles (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                payload TEXT NOT NULL
            )
            """,
        "work_actors" => """
            CREATE TABLE work_actors (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                profile_id TEXT REFERENCES agent_profiles(id),
                payload TEXT NOT NULL
            )
            """,
        "work_executions" when version >= 8 => """
            CREATE TABLE work_executions (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                work_item_id TEXT NOT NULL REFERENCES work_items(id),
                executor_id TEXT,
                attempt_number INTEGER NOT NULL,
                completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
                payload TEXT NOT NULL,
                UNIQUE (work_item_id, attempt_number)
            )
            """,
        "work_executions" => """
            CREATE TABLE work_executions (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                work_item_id TEXT NOT NULL REFERENCES work_items(id),
                executor_id TEXT NOT NULL REFERENCES work_actors(id),
                attempt_number INTEGER NOT NULL,
                completed INTEGER NOT NULL CHECK (completed IN (0, 1)),
                payload TEXT NOT NULL,
                UNIQUE (work_item_id, attempt_number)
            )
            """,
        "work_reviews" when version >= 9 => """
            CREATE TABLE work_reviews (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL CHECK (version = 1),
                work_item_id TEXT NOT NULL REFERENCES work_items(id),
                execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
                executor_id TEXT,
                reviewer_id TEXT,
                payload TEXT NOT NULL
            )
            """,
        "work_reviews" => """
            CREATE TABLE work_reviews (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL CHECK (version = 1),
                work_item_id TEXT NOT NULL REFERENCES work_items(id),
                execution_id TEXT NOT NULL UNIQUE REFERENCES work_executions(id),
                executor_id TEXT NOT NULL REFERENCES work_actors(id),
                reviewer_id TEXT NOT NULL REFERENCES work_actors(id),
                payload TEXT NOT NULL
            )
            """,
        "knowledge_documents" when version >= 13 => """
            CREATE TABLE knowledge_documents (
                id TEXT PRIMARY KEY NOT NULL,
                reference TEXT NOT NULL UNIQUE,
                kind TEXT NOT NULL,
                markdown TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NOT NULL,
                lifecycle TEXT NOT NULL,
                revision INTEGER NOT NULL CHECK (revision > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT,
                content_hash TEXT NOT NULL,
                owner TEXT NOT NULL CHECK (owner IN ('concept', 'source')),
                embedding_state TEXT NOT NULL
            )
            """,
        "knowledge_revisions" when version >= 13 => """
            CREATE TABLE knowledge_revisions (
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                revision INTEGER NOT NULL CHECK (revision > 0),
                reference TEXT NOT NULL,
                markdown TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NOT NULL,
                type TEXT,
                lifecycle TEXT NOT NULL,
                content_hash TEXT NOT NULL,
                actor TEXT NOT NULL,
                changed_at TEXT NOT NULL,
                operation TEXT NOT NULL,
                PRIMARY KEY (document_id, revision)
            )
            """,
        "knowledge_documents_fts" when version >= 13 => """
            CREATE VIRTUAL TABLE knowledge_documents_fts USING fts5(
                document_id UNINDEXED, reference, title, description, tags, content
            )
            """,
        "knowledge_types" => """
            CREATE TABLE knowledge_types (
                document_id TEXT PRIMARY KEY NOT NULL REFERENCES knowledge_documents(id) ON DELETE CASCADE,
                type TEXT NOT NULL
            )
            """,
        "knowledge_tags" => """
            CREATE TABLE knowledge_tags (
                tag TEXT PRIMARY KEY NOT NULL
            )
            """,
        "knowledge_document_tags" => """
            CREATE TABLE knowledge_document_tags (
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id) ON DELETE CASCADE,
                tag TEXT NOT NULL REFERENCES knowledge_tags(tag) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                PRIMARY KEY (document_id, tag)
            )
            """,
        "knowledge_sources" => """
            CREATE TABLE knowledge_sources (
                resource TEXT PRIMARY KEY NOT NULL
            )
            """,
        "knowledge_document_sources" => """
            CREATE TABLE knowledge_document_sources (
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id) ON DELETE CASCADE,
                resource TEXT NOT NULL REFERENCES knowledge_sources(resource) ON DELETE CASCADE,
                citation_id TEXT,
                title TEXT,
                position INTEGER NOT NULL,
                PRIMARY KEY (document_id, resource)
            )
            """,
        "knowledge_revision_tags" => """
            CREATE TABLE knowledge_revision_tags (
                document_id TEXT NOT NULL,
                revision INTEGER NOT NULL,
                tag TEXT NOT NULL REFERENCES knowledge_tags(tag) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                PRIMARY KEY (document_id, revision, tag),
                FOREIGN KEY (document_id, revision) REFERENCES knowledge_revisions(document_id, revision) ON DELETE CASCADE
            )
            """,
        "knowledge_revision_sources" => """
            CREATE TABLE knowledge_revision_sources (
                document_id TEXT NOT NULL,
                revision INTEGER NOT NULL,
                resource TEXT NOT NULL REFERENCES knowledge_sources(resource) ON DELETE CASCADE,
                citation_id TEXT,
                title TEXT,
                position INTEGER NOT NULL,
                PRIMARY KEY (document_id, revision, resource),
                FOREIGN KEY (document_id, revision) REFERENCES knowledge_revisions(document_id, revision) ON DELETE CASCADE
            )
            """,
        "knowledge_documents" => """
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
            )
            """,
        "knowledge_revisions" => """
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
            )
            """,
        "knowledge_edges" => """
            CREATE TABLE knowledge_edges (
                id TEXT PRIMARY KEY NOT NULL,
                from_ref TEXT NOT NULL,
                to_ref TEXT NOT NULL,
                relation TEXT NOT NULL,
                origin TEXT NOT NULL,
                evidence_ref TEXT NOT NULL,
                evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
                evidence_location TEXT,
                context TEXT NOT NULL,
                anchor TEXT,
                original_target TEXT,
                resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
                created_at TEXT NOT NULL
            )
            """,
        "knowledge_edge_history" => """
            CREATE TABLE knowledge_edge_history (
                history_id INTEGER PRIMARY KEY AUTOINCREMENT,
                edge_id TEXT NOT NULL,
                from_ref TEXT NOT NULL,
                to_ref TEXT NOT NULL,
                relation TEXT NOT NULL,
                origin TEXT NOT NULL,
                evidence_ref TEXT NOT NULL,
                evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
                evidence_location TEXT,
                context TEXT NOT NULL,
                anchor TEXT,
                original_target TEXT,
                resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
                created_at TEXT NOT NULL,
                archived_at TEXT NOT NULL
            )
            """,
        "knowledge_source_documents" => """
            CREATE TABLE knowledge_source_documents (
                document_id TEXT PRIMARY KEY NOT NULL REFERENCES knowledge_documents(id),
                source_path TEXT NOT NULL UNIQUE,
                source_hash TEXT NOT NULL,
                refreshed_at TEXT NOT NULL,
                state TEXT NOT NULL
            )
            """,
        "knowledge_aliases" => """
            CREATE TABLE knowledge_aliases (
                old_reference TEXT PRIMARY KEY NOT NULL,
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                created_at TEXT NOT NULL
            )
            """,
        "knowledge_embeddings" => """
            CREATE TABLE knowledge_embeddings (
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                revision INTEGER NOT NULL CHECK (revision > 0),
                model TEXT NOT NULL,
                dimensions INTEGER NOT NULL CHECK (dimensions > 0),
                vector BLOB NOT NULL,
                content_hash TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (document_id, revision, model)
            )
            """,
        "knowledge_indexing_jobs" => """
            CREATE TABLE knowledge_indexing_jobs (
                id TEXT PRIMARY KEY NOT NULL,
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                revision INTEGER NOT NULL CHECK (revision > 0),
                content_hash TEXT NOT NULL,
                state TEXT NOT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                error TEXT,
                requested_at TEXT NOT NULL,
                started_at TEXT,
                completed_at TEXT
            )
            """,
        "knowledge_changes" => """
            CREATE TABLE knowledge_changes (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                operation TEXT NOT NULL,
                reference TEXT NOT NULL,
                revision INTEGER,
                change_kind TEXT NOT NULL,
                changed_at TEXT NOT NULL
            )
            """,
        "knowledge_corpus_meta" => """
            CREATE TABLE knowledge_corpus_meta (
                key TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            )
            """,
        "knowledge_documents_fts" => """
            CREATE VIRTUAL TABLE knowledge_documents_fts USING fts5(
                document_id UNINDEXED, reference, title, description, tags, content, metadata
            )
            """,
        "plans" => """
            CREATE TABLE plans (
                id TEXT PRIMARY KEY NOT NULL,
                version INTEGER NOT NULL,
                payload TEXT NOT NULL
            )
            """,
        "knowledge_reviews" when version >= 14 => """
            CREATE TABLE knowledge_reviews (
                change_sequence INTEGER PRIMARY KEY NOT NULL REFERENCES knowledge_changes(sequence),
                id TEXT NOT NULL UNIQUE,
                document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
                reviewed_revision INTEGER NOT NULL CHECK (reviewed_revision > 0),
                reviewed_at TEXT NOT NULL,
                outcome TEXT NOT NULL CHECK (outcome IN ('accurate', 'updated', 'needsFollowUp')),
                summary TEXT NOT NULL,
                findings TEXT NOT NULL CHECK (json_valid(findings)),
                attribution_kind TEXT NOT NULL CHECK (attribution_kind IN ('human', 'agent')),
                attribution_label TEXT
            )
            """,
        _ => throw new InvalidOperationException($"Unknown table: {name}.")
    };

    private static string NormalizeSql(string sql) =>
        string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd(';').ToUpperInvariant();

    private static bool HasTable(SqliteCommand command, string table)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $table)";
        command.Parameters.AddWithValue("$table", table);
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    private const string AuditAggregateIndexSql = """
        CREATE INDEX audit_entries_aggregate_sequence
        ON audit_entries(aggregate_type, aggregate_id, sequence)
        """;

    private const string KnowledgeImportProvenanceIndexSql = """
        CREATE INDEX knowledge_import_provenance_document
        ON knowledge_import_provenance(document_id)
        """;

    private const string PlanSchemaSql = """
        CREATE TABLE plans (
            id TEXT PRIMARY KEY NOT NULL,
            version INTEGER NOT NULL,
            payload TEXT NOT NULL
        );
        """;

    private const string KnowledgeSchemaSql = """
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
        CREATE TABLE knowledge_edges (
            id TEXT PRIMARY KEY NOT NULL,
            from_ref TEXT NOT NULL,
            to_ref TEXT NOT NULL,
            relation TEXT NOT NULL,
            origin TEXT NOT NULL,
            evidence_ref TEXT NOT NULL,
            evidence_revision INTEGER NOT NULL CHECK (evidence_revision > 0),
            evidence_location TEXT,
            context TEXT NOT NULL,
            anchor TEXT,
            original_target TEXT,
            resolved INTEGER NOT NULL CHECK (resolved IN (0, 1)),
            created_at TEXT NOT NULL
        );
        CREATE TABLE knowledge_source_documents (
            document_id TEXT PRIMARY KEY NOT NULL REFERENCES knowledge_documents(id),
            source_path TEXT NOT NULL UNIQUE,
            source_hash TEXT NOT NULL,
            refreshed_at TEXT NOT NULL,
            state TEXT NOT NULL
        );
        CREATE TABLE knowledge_aliases (
            old_reference TEXT PRIMARY KEY NOT NULL,
            document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
            created_at TEXT NOT NULL
        );
        CREATE TABLE knowledge_embeddings (
            document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
            revision INTEGER NOT NULL CHECK (revision > 0),
            model TEXT NOT NULL,
            dimensions INTEGER NOT NULL CHECK (dimensions > 0),
            vector BLOB NOT NULL,
            content_hash TEXT NOT NULL,
            created_at TEXT NOT NULL,
            PRIMARY KEY (document_id, revision, model)
        );
        CREATE TABLE knowledge_indexing_jobs (
            id TEXT PRIMARY KEY NOT NULL,
            document_id TEXT NOT NULL REFERENCES knowledge_documents(id),
            revision INTEGER NOT NULL CHECK (revision > 0),
            content_hash TEXT NOT NULL,
            state TEXT NOT NULL,
            attempts INTEGER NOT NULL DEFAULT 0,
            error TEXT,
            requested_at TEXT NOT NULL,
            started_at TEXT,
            completed_at TEXT
        );
        CREATE TABLE knowledge_changes (
            sequence INTEGER PRIMARY KEY AUTOINCREMENT,
            operation TEXT NOT NULL,
            reference TEXT NOT NULL,
            revision INTEGER,
            change_kind TEXT NOT NULL,
            changed_at TEXT NOT NULL
        );
        CREATE TABLE knowledge_corpus_meta (
            key TEXT PRIMARY KEY NOT NULL,
            value TEXT NOT NULL
        );
        CREATE VIRTUAL TABLE knowledge_documents_fts USING fts5(
            document_id UNINDEXED, reference, title, description, tags, content, metadata
        );
        CREATE INDEX knowledge_edges_from ON knowledge_edges(from_ref, relation);
        CREATE INDEX knowledge_edges_to ON knowledge_edges(to_ref, relation);
        CREATE INDEX knowledge_jobs_state ON knowledge_indexing_jobs(state, requested_at);
        CREATE INDEX knowledge_changes_reference ON knowledge_changes(reference, sequence);
        """;

    private static readonly string[] StructuredKnowledgeTables =
    {
        "knowledge_documents",
        "knowledge_revisions",
        "knowledge_types",
        "knowledge_tags",
        "knowledge_document_tags",
        "knowledge_sources",
        "knowledge_document_sources",
        "knowledge_revision_tags",
        "knowledge_revision_sources",
        "knowledge_edges",
        "knowledge_source_documents",
        "knowledge_aliases",
        "knowledge_edge_history",
        "knowledge_embeddings",
        "knowledge_indexing_jobs",
        "knowledge_changes",
        "knowledge_corpus_meta",
        "knowledge_documents_fts"
    };

    private static readonly string StructuredKnowledgeSchemaSql = string.Join(";\n",
        StructuredKnowledgeTables.Select(name => ExpectedTableSql(name, 13))
    .Concat([
        "CREATE INDEX knowledge_edges_from ON knowledge_edges(from_ref, relation)",
        "CREATE INDEX knowledge_edges_to ON knowledge_edges(to_ref, relation)",
        "CREATE INDEX knowledge_jobs_state ON knowledge_indexing_jobs(state, requested_at)",
        "CREATE INDEX knowledge_changes_reference ON knowledge_changes(reference, sequence)",
        "CREATE INDEX knowledge_document_tags_tag ON knowledge_document_tags(tag, document_id)",
        "CREATE INDEX knowledge_document_sources_resource ON knowledge_document_sources(resource, document_id)"
    ]));

    internal static string WorkspaceSchemaSql => StructuredKnowledgeSchemaSql + ";"
        + WorkspaceLocalHistorySql
        + """
            CREATE TABLE knowledge_applied_events (event_id TEXT PRIMARY KEY NOT NULL, document_id TEXT NOT NULL);
            CREATE TABLE knowledge_event_heads (
                document_id TEXT NOT NULL, event_id TEXT NOT NULL, PRIMARY KEY(document_id, event_id));
            CREATE TABLE knowledge_outbox (event_id TEXT PRIMARY KEY NOT NULL, payload BLOB NOT NULL);
            PRAGMA user_version = 1;
            """;

    internal static string WorkspaceLocalHistorySql => string.Join(";",
        ExpectedTableSql("knowledge_reviews", 14),
        "CREATE INDEX knowledge_reviews_document_sequence ON knowledge_reviews(document_id, change_sequence)",
        ExpectedTriggerSql("knowledge_reviews_no_update"), ExpectedTriggerSql("knowledge_reviews_no_delete"),
        ExpectedTriggerSql("knowledge_reviews_no_replace"), ExpectedTableSql("audit_entries", 14),
        AuditAggregateIndexSql, ExpectedTriggerSql("audit_entries_no_update"), ExpectedTriggerSql("audit_entries_no_delete"),
        ExpectedTriggerSql("audit_entries_no_replace")) + ";";

    private static string ExpectedTriggerSql(string name) => name switch
    {
        "audit_entries_no_update" => """
            CREATE TRIGGER audit_entries_no_update BEFORE UPDATE ON audit_entries
            BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END
            """,
        "audit_entries_no_delete" => """
            CREATE TRIGGER audit_entries_no_delete BEFORE DELETE ON audit_entries
            BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END
            """,
        "audit_entries_no_replace" => """
            CREATE TRIGGER audit_entries_no_replace BEFORE INSERT ON audit_entries
            WHEN EXISTS (SELECT 1 FROM audit_entries WHERE entry_id = NEW.entry_id OR sequence = NEW.sequence)
            BEGIN SELECT RAISE(ABORT, 'Audit entries are append-only'); END
            """,
        "executions_no_completed_update" => """
            CREATE TRIGGER executions_no_completed_update BEFORE UPDATE ON work_executions
            WHEN OLD.completed = 1
            BEGIN SELECT RAISE(ABORT, 'Completed executions are immutable'); END
            """,
        "executions_no_delete" => """
            CREATE TRIGGER executions_no_delete BEFORE DELETE ON work_executions
            BEGIN SELECT RAISE(ABORT, 'Executions cannot be deleted'); END
            """,
        "executions_no_replace" => """
            CREATE TRIGGER executions_no_replace BEFORE INSERT ON work_executions
            WHEN EXISTS (SELECT 1 FROM work_executions WHERE id = NEW.id
                OR (work_item_id = NEW.work_item_id AND attempt_number = NEW.attempt_number))
            BEGIN SELECT RAISE(ABORT, 'Executions cannot be replaced'); END
            """,
        "reviews_no_update" => """
            CREATE TRIGGER reviews_no_update BEFORE UPDATE ON work_reviews
            BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END
            """,
        "reviews_no_delete" => """
            CREATE TRIGGER reviews_no_delete BEFORE DELETE ON work_reviews
            BEGIN SELECT RAISE(ABORT, 'Reviews are immutable'); END
            """,
        "reviews_no_replace" => """
            CREATE TRIGGER reviews_no_replace BEFORE INSERT ON work_reviews
            WHEN EXISTS (SELECT 1 FROM work_reviews WHERE id = NEW.id OR execution_id = NEW.execution_id)
            BEGIN SELECT RAISE(ABORT, 'Reviews cannot be replaced'); END
            """,
        "knowledge_reviews_no_update" => """
            CREATE TRIGGER knowledge_reviews_no_update BEFORE UPDATE ON knowledge_reviews
            BEGIN SELECT RAISE(ABORT, 'Knowledge reviews are immutable'); END
            """,
        "knowledge_reviews_no_delete" => """
            CREATE TRIGGER knowledge_reviews_no_delete BEFORE DELETE ON knowledge_reviews
            BEGIN SELECT RAISE(ABORT, 'Knowledge reviews are immutable'); END
            """,
        "knowledge_reviews_no_replace" => """
            CREATE TRIGGER knowledge_reviews_no_replace BEFORE INSERT ON knowledge_reviews
            WHEN EXISTS (SELECT 1 FROM knowledge_reviews WHERE id = NEW.id OR change_sequence = NEW.change_sequence)
            BEGIN SELECT RAISE(ABORT, 'Knowledge reviews cannot be replaced'); END
            """,
        _ => throw new InvalidOperationException($"Unknown safety trigger: {name}.")
    };

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
