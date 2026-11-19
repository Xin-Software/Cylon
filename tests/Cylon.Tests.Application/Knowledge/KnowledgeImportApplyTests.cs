using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Auditing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using static Cylon.Tests.Application.Knowledge.KnowledgeImportPreviewTests;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeImportApplyTests
{
    [Fact]
    public async Task Apply_CommitsAllEffectsOnceAndReplaysAfterRestartWithoutEmbeddings()
    {
        using var database = new SqliteTestDatabase();
        var id = Guid.NewGuid();
        KnowledgeImportPreview applied;
        const string markdown = "# Café  \r\n[B](b.md#anchor)\r\n";
        using (var provider = Provider(database.Path))
        {
            await Preview(provider, id, new("a.md", markdown), new("b.md", "# B"));
        }
        using (var provider = Provider(database.Path))
        {
            var concurrent = await Task.WhenAll(Enumerable.Range(0, 3)
                .Select(_ => Task.Run(() => Apply(provider, id))));
            applied = concurrent[0];
            Assert.All(concurrent, item => Assert.Equal("applied", item.Status));
            Assert.Equal(2, applied.Outcome!.ImportedDocuments);
            Assert.Equal(1, applied.Outcome.Relationships);
            Assert.Equal(3, applied.Outcome.Snapshot);
        }
        using (var restarted = Provider(database.Path))
        {
            var replay = await Apply(restarted, id);
            Assert.Equal(JsonSerializer.Serialize(applied), JsonSerializer.Serialize(replay));
            Assert.Equal(JsonSerializer.Serialize(applied), JsonSerializer.Serialize(await Read(restarted, id)));
            using var scope = restarted.CreateScope();
            var document = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
                .GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(new("concept:a"));
            Assert.Equal(markdown, document.Value!.Markdown);
            Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents"));
            Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_revisions"));
            Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM audit_entries"));
            Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE state = 'pending'"));
            Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_edges"));
            Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents_fts"));
            Assert.Equal(3L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_changes"));
            Assert.Equal(2L, Scalar(database.Path,
                "SELECT COUNT(*) FROM knowledge_import_provenance WHERE document_id IS NOT NULL AND imported_at IS NOT NULL"));
            Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL"));
            Assert.Equal(0L, Scalar(database.Path, "SELECT SUM(payload_bytes) FROM knowledge_import_previews"));
        }
    }

    [Fact]
    public async Task Apply_AcceptsTheLegacyContentFingerprintAfterReopen()
    {
        using var database = new SqliteTestDatabase();
        var id = Guid.NewGuid();
        using (var provider = Provider(database.Path))
        {
            await Preview(provider, Guid.NewGuid(), new KnowledgeBundleDocument("setup.md", "# Setup"));
            Execute(database.Path, """
                INSERT INTO knowledge_documents
                    (id, reference, kind, markdown, metadata, raw_frontmatter, lifecycle, revision,
                     created_at, content_hash, owner, embedding_state)
                VALUES ('11111111-1111-1111-1111-111111111111', 'concept:a', 'Concept', '# A', '{}', '', 'Stable', 1,
                    '2026-01-01T00:00:00.0000000+00:00', 'fixture-hash', 'concept', 'pending');
                INSERT INTO knowledge_aliases(old_reference, document_id, created_at)
                VALUES ('concept:old', '11111111-1111-1111-1111-111111111111', '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO knowledge_edges
                    (id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision, context, resolved, created_at)
                VALUES ('22222222-2222-2222-2222-222222222222', 'concept:a', 'concept:a', 'links_to',
                    'ImportedLink', 'concept:a', 1, 'Fixture', 1, '2026-01-01T00:00:00.0000000+00:00');
                INSERT INTO knowledge_changes(sequence, operation, reference, revision, change_kind, changed_at)
                VALUES (9, 'imported', 'concept:a', 1, 'content', '2026-01-01T00:00:00.0000000+00:00'),
                    (10, 'indexed', 'concept:a', 1, 'indexing', '2026-01-01T00:00:00.0000000+00:00');
                """);
            await Preview(provider, id, new KnowledgeBundleDocument("b.md", "# B"));
            // This hash uses the pre-EF fingerprint format for the rows above.
            Assert.Equal(1L, Scalar(database.Path, $"""
                SELECT COUNT(*) FROM knowledge_import_previews
                WHERE submission_id = '{id:D}'
                    AND baseline = '908A91E845FF165C9339F2A21BB5A8099F3CC7FDC12AB2BA6E38120822403245'
                """));
        }
        using var reopened = Provider(database.Path);
        Assert.Equal(11, (await Apply(reopened, id)).Outcome!.Snapshot);
    }

    [Fact]
    public async Task Apply_RejectsConflictsForTheWholeBundleAndSkipsIdenticalDocuments()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", "# Original"));
        await Apply(provider, first);
        var same = Guid.NewGuid();
        var identical = await Preview(provider, same, new KnowledgeBundleDocument("a.md", "# Original"));
        Assert.Equal("identical", Assert.Single(identical.Documents).Disposition);
        Assert.Equal(0, (await Apply(provider, same)).Outcome!.ImportedDocuments);
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_revisions"));

        var conflict = Guid.NewGuid();
        var preview = await Preview(provider, conflict, new("a.md", "# Changed"), new("new.md", "# New"));
        Assert.Contains(preview.Documents, item => item.Disposition == "conflict");
        using var scope = provider.CreateScope();
        var rejected = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<ApplyKnowledgeImportCommand, KnowledgeImportPreview>(new(conflict, Context()));
        Assert.True(rejected.IsFailure);
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal("previewed", (await Read(provider, conflict)).Status);
    }

    [Theory]
    [InlineData("UPDATE knowledge_documents SET markdown = '# Changed'")]
    [InlineData("UPDATE knowledge_documents SET metadata = '{\"extra\":\"changed\"}'")]
    [InlineData("UPDATE knowledge_documents SET concept_type = 'Changed'")]
    [InlineData("UPDATE knowledge_documents SET lifecycle = 'Draft'")]
    [InlineData("UPDATE knowledge_documents SET kind = 'Log'")]
    [InlineData("INSERT INTO knowledge_aliases SELECT 'concept:alias', id, created_at FROM knowledge_documents")]
    [InlineData("UPDATE knowledge_edges SET context = 'Changed'")]
    [InlineData("UPDATE knowledge_edges SET original_target = 'Changed'")]
    public async Task Apply_DetectsContentStateChangesAndPersistsStaleStatus(string sql)
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", "[self](#a)"));
        await Apply(provider, first);
        var pending = Guid.NewGuid();
        await Preview(provider, pending, new KnowledgeBundleDocument("b.md", "# B"));
        Execute(database.Path, sql);
        Assert.Equal("stale", (await Apply(provider, pending)).Status);
        Assert.Equal("stale", (await Read(provider, pending)).Status);
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL"));
    }

    [Fact]
    public async Task Apply_IgnoresIndexingOnlyChangesAndExpiresBeforeCheckingForStaleness()
    {
        using var database = new SqliteTestDatabase();
        var clock = new TestClock();
        using var provider = Provider(database.Path, clock: clock);
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", "# A"));
        await Apply(provider, first);
        var pending = Guid.NewGuid();
        await Preview(provider, pending, new KnowledgeBundleDocument("b.md", "# B"));
        Execute(database.Path, """
            UPDATE knowledge_documents SET embedding_state = 'failed';
            INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
            VALUES ('indexed', 'concept:a', 1, 'indexing', '2026-01-01T00:00:00.0000000+00:00')
            """);
        Assert.Equal("applied", (await Apply(provider, pending)).Status);
        var expired = Guid.NewGuid();
        var preview = await Preview(provider, expired, new KnowledgeBundleDocument("c.md", "# C"));
        Execute(database.Path, "UPDATE knowledge_documents SET markdown = '# Changed' WHERE reference = 'concept:a'");
        clock.Now = preview.ExpiresAt;
        Assert.Equal("expired", (await Apply(provider, expired)).Status);
        Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents"));
    }

    [Fact]
    public async Task Apply_ResolvesAliasesIgnoresOldPathsAndKeepsConceptEditingWithoutFiles()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("old.md", "# Original"));
        await Apply(provider, first);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var original = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(new("concept:old"));
        var moved = await bus.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(original.Value!.Id, 1, "concept:moved", Context()));
        Assert.True(moved.IsSuccess, moved.Error?.ToString());
        var pending = Guid.NewGuid();
        var preview = await Preview(provider, pending,
            new("old.md", "# Obsolete"), new("new.md", "[old](old.md#section)\n[missing](missing.md)"));
        Assert.Contains(preview.Documents, item => item.Disposition == "ignored_alias");
        Assert.Single(preview.Warnings);
        var applied = await Apply(provider, pending);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(1L, Scalar(database.Path,
            "SELECT COUNT(*) FROM knowledge_edges WHERE to_ref = 'concept:moved' AND original_target = 'old.md#section'"));
        var updated = await bus.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(original.Value.Id, 2, "# Edited without a file", new Dictionary<string, JsonElement>(),
                "Guideline", KnowledgeLifecycle.Stable, Context()));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());
    }

    [Fact]
    public async Task Apply_RollsBackAllEffectsAndLeavesPreviewRetryableWhenAuditFails()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var id = Guid.NewGuid();
        await Preview(provider, id, new("a.md", "[b](b.md)"), new("b.md", "# B"));
        Execute(database.Path, """
            CREATE TRIGGER reject_import_audit BEFORE INSERT ON audit_entries
            BEGIN SELECT RAISE(ABORT, 'Injected audit failure'); END
            """);
        await Assert.ThrowsAsync<SqliteException>(() => Apply(provider, id));
        foreach (var table in new[] { "knowledge_documents", "knowledge_revisions", "knowledge_changes",
            "knowledge_indexing_jobs", "knowledge_edges", "audit_entries", "knowledge_documents_fts" })
            Assert.Equal(0L, Scalar(database.Path, $"SELECT COUNT(*) FROM {table}"));
        Assert.Equal("previewed", (await Read(provider, id)).Status);
        Execute(database.Path, "DROP TRIGGER reject_import_audit");
        Assert.Equal("applied", (await Apply(provider, id)).Status);
    }

    [Fact]
    public async Task Equality_IgnoresMetadataKeyOrderAndKeepsIdenticalIdentityAndHistory()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        const string markdown = "---\ncustom: {a: 1, b: 2}\n---\n# A";
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", markdown));
        await Apply(provider, first);
        Execute(database.Path, """
            UPDATE knowledge_documents SET metadata = json_object(
                'rawFrontmatter', raw_frontmatter, 'custom', json('{"b":2,"a":1}'))
            """);
        var id = Guid.NewGuid();
        var preview = await Preview(provider, id, new KnowledgeBundleDocument("a.md", markdown));
        Assert.Equal("identical", Assert.Single(preview.Documents).Disposition);
        var before = Scalar(database.Path, "SELECT SUM(revision) FROM knowledge_documents");
        var applied = await Apply(provider, id);
        Assert.Equal(0, applied.Outcome!.ImportedDocuments);
        Assert.Equal(before, Scalar(database.Path, "SELECT SUM(revision) FROM knowledge_documents"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM audit_entries"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_indexing_jobs"));
        Assert.Equal(1L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents WHERE updated_at IS NULL"));
    }

    [Fact]
    public async Task Snapshot_IgnoresMetadataObjectOrderButDetectsContentChangesThatWereReverted()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", "---\ncustom: {a: 1, b: 2}\n---\n# A"));
        await Apply(provider, first);
        var pending = Guid.NewGuid();
        await Preview(provider, pending, new KnowledgeBundleDocument("b.md", "# B"));
        Execute(database.Path, """
            UPDATE knowledge_documents SET metadata = json_object(
                'rawFrontmatter', raw_frontmatter, 'custom', json('{"b":2,"a":1}'))
            """);
        Assert.Equal("applied", (await Apply(provider, pending)).Status);
        var reverted = Guid.NewGuid();
        await Preview(provider, reverted, new KnowledgeBundleDocument("c.md", "# C"));
        Execute(database.Path, """
            INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
            VALUES ('updated', 'concept:a', 2, 'content', '2026-01-01')
            """);
        Assert.Equal("stale", (await Apply(provider, reverted)).Status);
    }

    [Theory]
    [InlineData("from_ref", "concept:other")]
    [InlineData("to_ref", "concept:other")]
    [InlineData("relation", "supports")]
    [InlineData("origin", "OtherProjection")]
    [InlineData("evidence_location", "20")]
    [InlineData("context", "Different evidence")]
    [InlineData("anchor", "other-anchor")]
    [InlineData("original_target", "other.md")]
    public async Task Equality_ReportsRelationshipDifferencesAsConflicts(string column, string value)
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        const string markdown = "[Self](#a)";
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", markdown));
        await Apply(provider, first);
        Execute(database.Path, $"UPDATE knowledge_edges SET {column} = '{value}'");
        var id = Guid.NewGuid();
        var preview = await Preview(provider, id, new KnowledgeBundleDocument("a.md", markdown));
        Assert.Equal("conflict", Assert.Single(preview.Documents).Disposition);
    }

    [Theory]
    [InlineData("AuthoredAssertion")]
    [InlineData("InferredProposal")]
    public async Task Equality_PreservesSemanticAssertionsSeparatelyFromLinks(string origin)
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        var first = Guid.NewGuid();
        const string markdown = "[Self](#a)";
        await Preview(provider, first, new KnowledgeBundleDocument("a.md", markdown));
        await Apply(provider, first);
        Execute(database.Path, $"""
            INSERT INTO knowledge_edges
                SELECT 'semantic', from_ref, to_ref, 'supports', '{origin}', evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at
                FROM knowledge_edges
            """);
        var id = Guid.NewGuid();
        var preview = await Preview(provider, id, new KnowledgeBundleDocument("a.md", markdown));
        Assert.Equal("identical", Assert.Single(preview.Documents).Disposition);
        await Apply(provider, id);
        Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_edges"));
    }

    [Fact]
    public async Task Provenance_PreservesSubmissionContextAndUsesItForLaterEditingWithoutFiles()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var context = Context();
        var id = Guid.NewGuid();
        const string markdown = "[code](../../src/code.cs)";
        var preview = await bus.SendAsync<PreviewKnowledgeImportCommand, KnowledgeImportPreview>(
            new(new(id, "bundles/knowledge", [new("page.MD", markdown)]), context));
        Assert.True(preview.IsSuccess, preview.Error?.ToString());
        await Apply(provider, id);
        Assert.Equal(1L, Scalar(database.Path, $"""
            SELECT COUNT(*) FROM knowledge_import_provenance
            WHERE submission_id = '{id:D}' AND bundle_root = 'bundles/knowledge'
                AND path = 'page.MD' AND submitted_by = '{context.ActorId:D}'
                AND length(content_hash) = 64 AND document_id IS NOT NULL AND imported_at IS NOT NULL
            """));
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var document = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(new("concept:page"));
        var update = await bus.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(document.Value!.Id, 1, markdown + "\n# Edited", new Dictionary<string, JsonElement>(),
                "Concept", KnowledgeLifecycle.Stable, Context()));
        Assert.True(update.IsSuccess, update.Error?.ToString());
        var links = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(new("concept:page"));
        Assert.Equal("source:src/code.cs", Assert.Single(links.Value!.Items).ToReference);
    }

    [Fact]
    public async Task Apply_RollsBackWhenTheExistingAuditBoundaryRejectsTheWrite()
    {
        using var database = new SqliteTestDatabase();
        using var provider = Provider(database.Path, configure: services =>
            services.AddScoped<IAuditLog, RejectingAuditLog>());
        var id = Guid.NewGuid();
        await Preview(provider, id, new KnowledgeBundleDocument("a.md", "# A"));
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<ApplyKnowledgeImportCommand, KnowledgeImportPreview>(new(id, Context()));
        Assert.True(result.IsFailure);
        Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_documents"));
        Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_revisions"));
        Assert.Equal(0L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_indexing_jobs"));
        Assert.Equal("previewed", (await Read(provider, id)).Status);
    }

    [Fact]
    public async Task Apply_RollsBackRelationshipsAuditsAndProvenanceWhenTheFinalOutcomeWriteFails()
    {
        using var database = new SqliteTestDatabase();
        var id = Guid.NewGuid();
        using (var provider = Provider(database.Path))
        {
            await Preview(provider, id, new("a.md", "[B](b.md)"), new("b.md", "# B"));
            Execute(database.Path, """
                CREATE TRIGGER reject_outcome AFTER UPDATE ON knowledge_import_previews
                WHEN json_extract(NEW.preview, '$.Status') = 'applied'
                BEGIN SELECT RAISE(ABORT, 'Injected outcome failure'); END
                """);
            var failure = await Assert.ThrowsAsync<SqliteException>(() => Apply(provider, id));
            Assert.Contains("Injected outcome failure", failure.Message);
        }
        using var reopened = Provider(database.Path);
        var preview = await Read(reopened, id);
        Assert.Equal("previewed", preview.Status);
        Assert.Null(preview.Outcome);
        foreach (var table in new[] { "knowledge_documents", "knowledge_revisions", "knowledge_edges",
            "knowledge_documents_fts", "knowledge_indexing_jobs", "knowledge_changes", "audit_entries" })
            Assert.Equal(0L, Scalar(database.Path, $"SELECT COUNT(*) FROM {table}"));
        Assert.Equal(2L, Scalar(database.Path, "SELECT COUNT(*) FROM knowledge_import_provenance"));
        Assert.Equal(0L, Scalar(database.Path,
            "SELECT COUNT(*) FROM knowledge_import_provenance WHERE document_id IS NOT NULL OR imported_at IS NOT NULL"));
        Assert.Equal(1L, Scalar(database.Path,
            "SELECT COUNT(*) FROM knowledge_import_previews WHERE payload IS NOT NULL AND payload_bytes > 0"));
        Execute(database.Path, "DROP TRIGGER reject_outcome");
        var applied = await Apply(reopened, id);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(3, applied.Outcome!.Snapshot);
    }

    private sealed class RejectingAuditLog : IAuditLog
    {
        public Task<Result<Unit>> AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(Error.System("Injected audit boundary failure.").ToFailureResult<Unit>());

        public Task<IReadOnlyList<AuditEntry>> ReadAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);

        public Task<IReadOnlyList<AuditEntry>> ReadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }

    internal static async Task<KnowledgeImportPreview> Apply(ServiceProvider provider, Guid id)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<ApplyKnowledgeImportCommand, KnowledgeImportPreview>(new(id, Context()));
        Assert.True(result.IsSuccess, result.Error?.ToString());
        return result.Value!;
    }

    internal static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
