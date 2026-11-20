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
    public void FreshDatabase_CreatesKnowledgeSchema()
    {
        using var provider = Provider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_documents'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_revisions'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_documents_fts'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_edge_history'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_types'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_document_tags'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_document_sources'"));
        Assert.Equal("wal", Sql("PRAGMA journal_mode")?.ToString());
    }

    [Fact]
    public void VersionTwelveUpgrade_ResetsKnowledgeOnceAndPreservesPlansAndWorkItems()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Sql("INSERT INTO plans (id, version, payload) VALUES ('plan-1', 1, '{\"title\":\"Keep\"}')");
        Sql("INSERT INTO work_items (id, version, payload) VALUES ('item-1', 1, '{\"title\":\"Keep\"}')");
        _database.RestoreLegacyKnowledgeTables(12);

        using (var upgraded = Provider())
        using (var scope = upgraded.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_revisions"));
        Assert.Equal("{\"title\":\"Keep\"}", Sql("SELECT payload FROM plans WHERE id = 'plan-1'"));
        Assert.Equal("{\"title\":\"Keep\"}", Sql("SELECT payload FROM work_items WHERE id = 'item-1'"));

        using (var reopened = Provider())
        using (var scope = reopened.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal("{\"title\":\"Keep\"}", Sql("SELECT payload FROM plans WHERE id = 'plan-1'"));
        Assert.Equal("{\"title\":\"Keep\"}", Sql("SELECT payload FROM work_items WHERE id = 'item-1'"));
    }

    [Fact]
    public void VersionElevenUpgrade_RemovesRetiredImportStorage()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        _database.RestoreLegacyKnowledgeTables(11);
        Sql("""
            CREATE TABLE knowledge_import_previews (
                submission_id TEXT PRIMARY KEY NOT NULL,
                fingerprint TEXT NOT NULL,
                preview TEXT NOT NULL,
                baseline TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                payload TEXT,
                payload_bytes INTEGER NOT NULL CHECK (payload_bytes >= 0)
            );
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
            );
            CREATE INDEX knowledge_import_provenance_document
                ON knowledge_import_provenance(document_id);
            INSERT INTO knowledge_import_previews
                (submission_id, fingerprint, preview, baseline, expires_at, payload, payload_bytes)
            VALUES
                ('90000000-0000-4000-8000-000000000001', 'fingerprint', '{}', 'baseline',
                 '2026-01-02T00:00:00.0000000+00:00', '{"documents":[]}', 16);
            INSERT INTO knowledge_import_provenance
                (submission_id, reference, path, content_hash, bundle_root, submitted_by, submitted_at)
            VALUES
                ('90000000-0000-4000-8000-000000000001', 'concept:preserved', 'preserved.md',
                 'hash', 'knowledge', '{"kind":"agent","label":"historical"}',
                 '2026-01-01T00:00:00.0000000+00:00');
            """);
        Sql("PRAGMA user_version = 11");

        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        scope2.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_import_previews'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_import_provenance'"));
    }

    [Fact]
    public void VersionFour_UpgradeAddsRelationshipHistory()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        _database.RestoreLegacyKnowledgeTables(4);
        Sql("""
            DROP TABLE IF EXISTS knowledge_import_provenance;
            DROP TABLE IF EXISTS knowledge_import_previews;
            """);
        _database.RestoreLegacyAuditSchema();
        _database.RestoreLegacyExecutionSchema();
        _database.RestoreLegacyReviewSchema();

        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        scope2.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_edge_history'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'plans'"));
    }

    [Fact]
    public void VersionFive_UpgradeAddsPlansWithoutChangingKnowledgeHistory()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        _database.RestoreLegacyKnowledgeTables(5);
        Sql("""
            DROP TABLE IF EXISTS knowledge_import_provenance;
            DROP TABLE IF EXISTS knowledge_import_previews;
            DROP TABLE plans;
            INSERT INTO knowledge_edge_history
                (edge_id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision, context,
                 resolved, created_at, archived_at)
            VALUES
                ('edge-1', 'concept:kept', 'concept:target', 'links_to', 'MarkdownLink',
                 'concept:kept', 1, 'Evidence', 0, '2026-01-01', '2026-01-02');
            PRAGMA user_version = 5
            """);
        _database.RestoreLegacyAuditSchema();
        _database.RestoreLegacyExecutionSchema();
        _database.RestoreLegacyReviewSchema();

        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        scope2.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM knowledge_edge_history WHERE edge_id = 'edge-1'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'plans'"));
    }

    [Fact]
    public void MainVersionFour_UpgradeAddsKnowledgeAndHistoryWithoutRemovingPlans()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        Sql("""
            INSERT INTO plans (id, version, payload) VALUES ('plan-1', 1, '{"title":"Keep"}');
            PRAGMA user_version = 4
            """);

        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        scope2.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'plans'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_documents'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_edge_history'"));
        Assert.Equal("{\"title\":\"Keep\"}", Sql("SELECT payload FROM plans WHERE id = 'plan-1'"));
    }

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
        DropKnowledgeSchema();
        Sql("""
            DROP TABLE work_reviews;
            DROP TABLE work_executions;
            DROP TABLE work_actors;
            DROP TABLE agent_profiles;
            DROP TABLE plans;
            PRAGMA user_version = 1;
            """);
        var payloadBefore = Sql("SELECT payload FROM work_items");
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        var services = reopenedScope.ServiceProvider;
        Assert.Equal(item.Title, (await services.GetRequiredService<IStore<WorkItem, WorkItemId>>().LoadAsync(item.Id)).Value!.Title);
        Assert.Equal([entry], await services.GetRequiredService<IAuditLog>().ReadAllAsync());
        Assert.Equal(payloadBefore, Sql("SELECT payload FROM work_items"));
        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(4L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name IN ('work_executions', 'work_actors', 'agent_profiles', 'plans')"));
    }

    [Fact]
    public void VersionTwo_UpgradeFailurePreservesVersionAndExistingTables()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        Sql("""
            DROP TABLE work_reviews;
            CREATE TABLE work_reviews (id TEXT);
            PRAGMA user_version = 2;
            """);
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal(2L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'work_executions'"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'reviews_no_update'"));
    }

    [Theory]
    [InlineData("work_items")]
    [InlineData("work_item_dependencies")]
    [InlineData("audit_entries")]
    [InlineData("agent_profiles")]
    [InlineData("work_actors")]
    [InlineData("work_executions")]
    public void VersionTwo_MissingSourceTableRejectsUpgradeWithoutSchemaOrVersionChanges(string table)
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        Sql($"DROP TABLE work_reviews; DROP TABLE {table}; PRAGMA user_version = 2");
        var schemaBefore = Sql("SELECT group_concat(sql) FROM sqlite_master");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal(2L, Sql("PRAGMA user_version"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'work_reviews'"));
        Assert.Equal(schemaBefore, Sql("SELECT group_concat(sql) FROM sqlite_master"));
    }

    [Theory]
    [InlineData(1, "DROP TABLE work_reviews; DROP TABLE work_executions; DROP TABLE work_actors; DROP TABLE agent_profiles; DROP TRIGGER audit_entries_no_delete")]
    [InlineData(2, "DROP TABLE work_reviews; ALTER TABLE work_executions DROP COLUMN payload")]
    [InlineData(2, "DROP TABLE work_reviews; DROP TRIGGER executions_no_completed_update")]
    [InlineData(3, "DROP TRIGGER reviews_no_replace")]
    [InlineData(3, "ALTER TABLE work_reviews DROP COLUMN payload")]
    public void SupportedVersion_RejectsMissingColumnsOrSafetyTriggersWithoutChanges(int version, string corrupt)
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        Sql($"{corrupt}; PRAGMA user_version = {version}");
        var before = Sql("SELECT group_concat(sql) FROM sqlite_master");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal((long)version, Sql("PRAGMA user_version"));
        Assert.Equal(before, Sql("SELECT group_concat(sql) FROM sqlite_master"));
    }

    [Fact]
    public void VersionTwo_RejectsMissingAttemptUniquenessConstraintBeforeUpgrade()
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        var executionSchema = ((string)Sql("SELECT sql FROM sqlite_master WHERE name = 'work_executions'")!)
            .Replace(",\n    UNIQUE (work_item_id, attempt_number)", "");
        Assert.DoesNotContain("UNIQUE (work_item_id, attempt_number)", executionSchema);
        var triggers = (string)Sql("SELECT group_concat(sql, ';') FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'work_executions'")!;
        Sql($"DROP TABLE work_reviews; DROP TABLE work_executions; {executionSchema}; {triggers}; PRAGMA user_version = 2");
        var before = Sql("SELECT group_concat(sql) FROM sqlite_master");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal(2L, Sql("PRAGMA user_version"));
        Assert.Equal(before, Sql("SELECT group_concat(sql) FROM sqlite_master"));
        Assert.Equal(0L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'work_reviews'"));
    }

    [Theory]
    [InlineData(1, "audit_entries", "audit_entries_no_update", "UPDATE")]
    [InlineData(2, "work_executions", "executions_no_completed_update", "UPDATE")]
    [InlineData(3, "work_reviews", "reviews_no_update", "UPDATE")]
    [InlineData(3, "work_reviews", "reviews_no_delete", "DELETE")]
    [InlineData(3, "work_reviews", "reviews_no_replace", "INSERT")]
    public void SupportedVersion_RejectsNamedNoOpSafetyTriggerWithoutSchemaChanges(
        int version, string table, string trigger, string operation)
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        if (version < 3)
            Sql("DROP TABLE work_reviews");
        if (version < 2)
            Sql("DROP TABLE work_executions; DROP TABLE work_actors; DROP TABLE agent_profiles");
        if (version < 4)
            Sql("DROP TABLE plans");
        Sql($"""
            DROP TRIGGER {trigger};
            CREATE TRIGGER {trigger} BEFORE {operation} ON {table} BEGIN SELECT 1; END;
            PRAGMA user_version = {version};
            """);
        var before = Sql("SELECT group_concat(sql) FROM sqlite_master");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal((long)version, Sql("PRAGMA user_version"));
        Assert.Equal(before, Sql("SELECT group_concat(sql) FROM sqlite_master"));
    }

    [Theory]
    [InlineData("work_reviews", " CHECK (version = 1)")]
    [InlineData("work_executions", " CHECK (completed IN (0, 1))")]
    public void VersionThree_RejectsMissingRequiredCheckConstraintWithoutChanges(string table, string check)
    {
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DropKnowledgeSchema();
        var schema = ((string)Sql($"SELECT sql FROM sqlite_master WHERE name = '{table}'")!).Replace(check, "");
        var triggers = (string)Sql($"SELECT group_concat(sql, ';') FROM sqlite_master WHERE type = 'trigger' AND tbl_name = '{table}'")!;
        Sql($"DROP TABLE {table}; {schema}; {triggers}; DROP TABLE plans; PRAGMA user_version = 3");
        var before = Sql("SELECT group_concat(sql) FROM sqlite_master");
        using var reopened = Provider();
        using var scope2 = reopened.CreateScope();
        Assert.Throws<InvalidOperationException>(() => scope2.ServiceProvider.GetRequiredService<IUnitOfWork>());
        Assert.Equal(3L, Sql("PRAGMA user_version"));
        Assert.Equal(before, Sql("SELECT group_concat(sql) FROM sqlite_master"));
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
        DropKnowledgeSchema();
        Sql("""
            DROP TABLE work_reviews;
            DROP TABLE work_executions;
            DROP TABLE work_actors;
            DROP TABLE agent_profiles;
            DROP TABLE plans;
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

    [Fact]
    public async Task VersionThree_UpgradeAddsPlansWithoutChangingExistingData()
    {
        var context = new MutationContext(new WorkActorId(Guid.NewGuid()), DateTimeOffset.UtcNow);
        var item = WorkItemMutations.Create(null, "Existing", "Description", WorkItemKind.General,
            [], [], new WorkItemDependencyGraph([]), context).Value!.Item1;
        using (var provider = Provider())
        using (var scope = provider.CreateScope())
        {
            var services = scope.ServiceProvider;
            await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct =>
            {
                Assert.True(services.GetRequiredService<IStore<WorkItem, WorkItemId>>().Add(item).IsSuccess);
                return await services.GetRequiredService<IAuditLog>().AppendAsync(new AuditEntry(
                    Guid.NewGuid(), nameof(WorkItem), item.Id.Value, 1, context.ActorId, context.Now,
                    "LegacyEvent", 1, "{}"), ct);
            });
        }
        DropKnowledgeSchema();
        Sql("DROP TABLE plans; PRAGMA user_version = 3");
        var before = Sql("SELECT payload FROM work_items");
        using var reopened = Provider();
        using var reopenedScope = reopened.CreateScope();
        Assert.True((await reopenedScope.ServiceProvider.GetRequiredService<IStore<WorkItem, WorkItemId>>()
            .LoadAsync(item.Id)).IsSuccess);
        Assert.Equal(before, Sql("SELECT payload FROM work_items"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM audit_entries"));
        Assert.Equal(13L, Sql("PRAGMA user_version"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'plans'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_documents'"));
        Assert.Equal(1L, Sql("SELECT COUNT(*) FROM sqlite_master WHERE name = 'knowledge_edge_history'"));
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

    private void DropKnowledgeSchema()
    {
        Sql("""
            DROP TABLE IF EXISTS knowledge_import_provenance;
            DROP TABLE IF EXISTS knowledge_import_previews;
            DROP TABLE IF EXISTS knowledge_revision_sources;
            DROP TABLE IF EXISTS knowledge_revision_tags;
            DROP TABLE IF EXISTS knowledge_document_sources;
            DROP TABLE IF EXISTS knowledge_document_tags;
            DROP TABLE IF EXISTS knowledge_sources;
            DROP TABLE IF EXISTS knowledge_tags;
            DROP TABLE IF EXISTS knowledge_types;
            DROP TABLE knowledge_edge_history;
            DROP TABLE knowledge_documents_fts;
            DROP TABLE knowledge_indexing_jobs;
            DROP TABLE knowledge_embeddings;
            DROP TABLE knowledge_aliases;
            DROP TABLE knowledge_source_documents;
            DROP TABLE knowledge_revisions;
            DROP TABLE knowledge_edges;
            DROP TABLE knowledge_changes;
            DROP TABLE knowledge_corpus_meta;
            DROP TABLE knowledge_documents;
            """);
        _database.RestoreLegacyAuditSchema();
        _database.RestoreLegacyExecutionSchema();
        _database.RestoreLegacyReviewSchema();
    }

}
