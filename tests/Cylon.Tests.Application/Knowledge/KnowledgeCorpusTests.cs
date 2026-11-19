using System.Text.Json;
using System.Data.Common;
using Cylon.Application.Auditing;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using ImportKnowledgeCommand = Cylon.Tests.Application.Knowledge.ImportKnowledgeFixtureCommand;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeCorpusTests
{
    [Fact]
    public async Task RevisionHistory_ReadsDocumentAuditsOnceAndUsesLatestSequencePerRevision()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var created = await scope.ServiceProvider.GetRequiredService<ICommandBus>()
            .SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    "concept:custom/batched-history",
                    "# Original",
                    [],
                    "guidance",
                    KnowledgeLifecycle.Stable,
                    CallerContext(AttributionKind.Human, "original", DateTimeOffset.UtcNow)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                WITH RECURSIVE revisions(number) AS (
                    SELECT 2 UNION ALL SELECT number + 1 FROM revisions WHERE number < 100
                )
                INSERT INTO knowledge_revisions
                    SELECT document_id, number, reference, markdown, metadata, raw_frontmatter,
                           concept_type, lifecycle, content_hash, actor, changed_at, operation
                    FROM knowledge_revisions CROSS JOIN revisions WHERE revision = 1;
                INSERT INTO audit_entries
                    (entry_id, aggregate_type, aggregate_id, aggregate_version, occurred_at,
                     event_type, schema_version, payload, attribution)
                VALUES
                    ('latest', 'KnowledgeDocument', $id, 1, '2026-01-01', 'test', 2, '{}',
                     '{"Kind":20,"Label":"latest","Source":10}'),
                    ('older-claim', 'KnowledgeDocument', $id, 2, '2026-01-01', 'test', 2, '{}',
                     '{"Kind":10,"Label":"older","Source":10}'),
                    ('latest-unknown', 'KnowledgeDocument', $id, 2, '2026-01-01', 'test', 1, '{}', NULL),
                    ('different-type', 'WorkItem', $id, 3, '2026-01-01', 'test', 2, '{}', 'invalid');
                WITH RECURSIVE audits(number) AS (
                    SELECT 1 UNION ALL SELECT number + 1 FROM audits WHERE number < 100000
                )
                INSERT INTO audit_entries
                    (entry_id, aggregate_type, aggregate_id, aggregate_version, occurred_at,
                     event_type, schema_version, payload, attribution)
                    SELECT 'unrelated-' || number, 'KnowledgeDocument', 'unrelated', number,
                           '2026-01-01', 'test', 2, '{}', 'invalid' FROM audits;
                """;
            seed.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
            seed.ExecuteNonQuery();
        }

        var history = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
                new GetKnowledgeHistoryQuery("concept:custom/batched-history"));

        Assert.True(history.IsSuccess, history.Error?.ToString());
        Assert.Equal(100, history.Value!.Items.Length);
        var firstRevision = Assert.Single(history.Value.Items, item => item.Revision == 1);
        Assert.Equal(new CallerAttribution(AttributionKind.Agent, "latest", AttributionSource.Caller),
            firstRevision.Attribution);
        Assert.All(history.Value.Items.Where(item => item.Revision != 1), item =>
            Assert.Equal(new CallerAttribution(AttributionKind.Unknown, null, AttributionSource.Legacy),
                item.Attribution));
        using var planConnection = new SqliteConnection($"Data Source={database.Path}");
        planConnection.Open();
        using var planCommand = planConnection.CreateCommand();
        planCommand.CommandText = """
            EXPLAIN QUERY PLAN
            SELECT aggregate_version, attribution
            FROM audit_entries
            WHERE aggregate_type = 'KnowledgeDocument' AND aggregate_id = $id
            ORDER BY sequence
            """;
        planCommand.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
        using var planReader = planCommand.ExecuteReader();
        var plan = new List<string>();
        while (planReader.Read())
            plan.Add(planReader.GetString(3));
        Assert.Contains(plan, step => step.Contains(
            "USING INDEX audit_entries_aggregate_sequence (aggregate_type=? AND aggregate_id=?)",
            StringComparison.Ordinal));
        Assert.DoesNotContain(plan, step => step.Contains("SCAN", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, step => step.Contains("TEMP B-TREE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(AttributionKind.Human, "requester")]
    [InlineData(AttributionKind.Agent, "copilot-agent")]
    public async Task CallerAttribution_ConceptCreateUpdateAndMovePreserveClaims(
        AttributionKind kind,
        string label)
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var now = DateTimeOffset.UtcNow;

        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/caller-attribution",
                "# Original",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(kind, label, now)));
        Assert.True(created.IsSuccess, created.Error?.ToString());
        var updateLabel = $"{label} updater";
        var moveLabel = $"{label} mover";

        var staleUpdate = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value!.Id,
                0,
                "# Stale",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(kind, label, now.AddSeconds(1))));
        Assert.True(staleUpdate.IsFailure);

        var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value.Id,
                1,
                "# Updated",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(kind, updateLabel, now.AddMinutes(1))));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());
        Assert.Equal(2, updated.Value!.Revision);

        var moved = await commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value.Id,
                2,
                "concept:custom/caller-attribution-moved",
                CallerContext(kind, moveLabel, now.AddMinutes(2))));
        Assert.True(moved.IsSuccess, moved.Error?.ToString());
        Assert.Equal(3, moved.Value!.Revision);

        var oldReference = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
                new GetKnowledgeDocumentQuery("concept:custom/caller-attribution"));
        Assert.True(oldReference.IsSuccess, oldReference.Error?.ToString());
        Assert.Equal("concept:custom/caller-attribution-moved", oldReference.Value!.Reference);

        var auditEntries = (await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync())
            .Where(entry => entry.AggregateId == created.Value.Id)
            .OrderBy(entry => entry.AggregateVersion)
            .ToArray();
        Assert.Equal(3, auditEntries.Length);
        foreach (var entry in auditEntries)
        {
            Assert.Null(entry.ActorId);
            Assert.Equal(2, entry.SchemaVersion);
            Assert.Equal((Cylon.Domain.AttributionKind)kind, entry.Attribution.Kind);
            Assert.Equal(entry.AggregateVersion switch
            {
                1 => label,
                2 => updateLabel,
                3 => moveLabel,
                _ => throw new InvalidOperationException("Unexpected knowledge revision.")
            }, entry.Attribution.Label);
            Assert.Equal(Cylon.Domain.AttributionSource.Caller, entry.Attribution.Source);
            using var payload = JsonDocument.Parse(entry.SerializedPayload);
            var attribution = payload.RootElement.GetProperty("Attribution");
            Assert.Equal((int)kind, attribution.GetProperty("Kind").GetInt32());
            Assert.Equal(entry.Attribution.Label, attribution.GetProperty("Label").GetString());
            Assert.False(payload.RootElement.TryGetProperty("Actor", out _));
        }

        var history = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
                new GetKnowledgeHistoryQuery("concept:custom/caller-attribution-moved"));
        Assert.True(history.IsSuccess, history.Error?.ToString());
        Assert.Equal([3, 2, 1], history.Value!.Items.Select(item => item.Revision));
        Assert.Equal([moveLabel, updateLabel, label], history.Value.Items.Select(item => item.Attribution.Label));
        Assert.All(history.Value.Items, item =>
        {
            Assert.Equal(kind, item.Attribution.Kind);
            Assert.Equal(AttributionSource.Caller, item.Attribution.Source);
            Assert.Equal("unknown", item.Actor);
        });

        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*), MIN(actor), MAX(actor)
            FROM knowledge_revisions
            WHERE document_id = $id
            """;
        command.Parameters.AddWithValue("$id", created.Value.Id.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(3, reader.GetInt32(0));
        Assert.Equal("unknown", reader.GetString(1));
        Assert.Equal("unknown", reader.GetString(2));
    }

    [Theory]
    [InlineData(AttributionKind.Human, "import operator")]
    [InlineData(AttributionKind.Agent, "bundle-agent")]
    public async Task CallerAttribution_CurrentImportPreservesClaimsWithoutEmbeddingService(
        AttributionKind kind,
        string label)
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-caller-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "caller-import.md"),
                "---\ntype: guidance\ntitle: Caller import\n---\n# Caller import\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var now = DateTimeOffset.UtcNow;

            var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(CallerContext(kind, label, now)));
            Assert.True(imported.IsSuccess, imported.Error?.ToString());
            Assert.Equal(1, imported.Value!.ImportedDocuments);

            var history = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
                .GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
                    new GetKnowledgeHistoryQuery("concept:caller-import"));
            Assert.True(history.IsSuccess, history.Error?.ToString());
            Assert.Equal("unknown", Assert.Single(history.Value!.Items).Actor);
            Assert.Equal(kind, history.Value.Items[0].Attribution.Kind);
            Assert.Equal(label, history.Value.Items[0].Attribution.Label);
            Assert.Equal(AttributionSource.Caller, history.Value.Items[0].Attribution.Source);

            var repeated = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(CallerContext(kind, label, now.AddMinutes(1))));
            Assert.True(repeated.IsSuccess, repeated.Error?.ToString());
            Assert.Equal(1, repeated.Value!.UnchangedDocuments);

            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "caller-import.md"),
                "---\ntype: guidance\ntitle: Caller import\n---\n# Caller import updated\n");
            var updatedImport = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(CallerContext(kind, $"{label} updater", now.AddMinutes(2))));
            Assert.True(updatedImport.IsFailure);
            Assert.Contains("conflicting", updatedImport.Error!.Message, StringComparison.OrdinalIgnoreCase);

            var revisedHistory = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
                .GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
                    new GetKnowledgeHistoryQuery("concept:caller-import"));
            Assert.True(revisedHistory.IsSuccess, revisedHistory.Error?.ToString());
            Assert.Equal([1], revisedHistory.Value!.Items.Select(item => item.Revision));
            Assert.Equal([label], revisedHistory.Value.Items.Select(item => item.Attribution.Label));
            Assert.All(revisedHistory.Value.Items, item =>
            {
                Assert.Equal(kind, item.Attribution.Kind);
                Assert.Equal(AttributionSource.Caller, item.Attribution.Source);
                Assert.Equal("unknown", item.Actor);
            });

            var auditEntries = (await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync())
                .OrderBy(entry => entry.AggregateVersion)
                .ToArray();
            Assert.Single(auditEntries);
            Assert.All(auditEntries, entry =>
            {
                Assert.Null(entry.ActorId);
                Assert.Equal((Cylon.Domain.AttributionKind)kind, entry.Attribution.Kind);
                Assert.Equal(2, entry.SchemaVersion);
                Assert.Equal(Cylon.Domain.AttributionSource.Caller, entry.Attribution.Source);
            });
            Assert.Equal([label], auditEntries.Select(entry => entry.Attribution.Label));
            foreach (var auditEntry in auditEntries)
            {
                using var payload = JsonDocument.Parse(auditEntry.SerializedPayload);
                var attribution = payload.RootElement.GetProperty("Attribution");
                Assert.Equal((int)kind, attribution.GetProperty("Kind").GetInt32());
                Assert.Equal(auditEntry.Attribution.Label, attribution.GetProperty("Label").GetString());
                Assert.False(payload.RootElement.TryGetProperty("Actor", out _));
            }

            var document = await scope.ServiceProvider.GetRequiredService<IQueryBus>()
                .GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
                    new GetKnowledgeDocumentQuery("concept:caller-import"));
            Assert.True(document.IsSuccess, document.Error?.ToString());
            Assert.Equal("pending", document.Value!.IndexingState);

            using var connection = new SqliteConnection($"Data Source={database.Path}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT actor
                FROM knowledge_revisions
                WHERE document_id = $id
                ORDER BY revision
                """;
            command.Parameters.AddWithValue("$id", document.Value.Id.ToString("D"));
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("unknown", reader.GetString(0));
            Assert.False(reader.Read());
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidCallerAttribution_LeavesConceptAndImportWritesUnchanged()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var invalidContext = new MutationContext(Guid.Empty, DateTimeOffset.UtcNow);

        var create = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/invalid-attribution",
                "# Invalid",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                invalidContext));
        var import = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(invalidContext));

        Assert.True(create.IsFailure);
        Assert.True(import.IsFailure);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync());
        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM knowledge_documents),
                (SELECT COUNT(*) FROM knowledge_revisions),
                (SELECT COUNT(*) FROM knowledge_changes),
                (SELECT COUNT(*) FROM knowledge_indexing_jobs)
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0, reader.GetInt32(0));
        Assert.Equal(0, reader.GetInt32(1));
        Assert.Equal(0, reader.GetInt32(2));
        Assert.Equal(0, reader.GetInt32(3));
    }

    [Fact]
    public async Task ImportAuditFailure_RollsBackDocumentRevisionAndIndexingWrites()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-import-rollback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "rollback.md"),
                "---\ntype: guidance\n---\n# Roll back\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditLog>();
            await audit.ReadAllAsync();
            using (var connection = new SqliteConnection($"Data Source={database.Path}"))
            {
                connection.Open();
                using var trigger = connection.CreateCommand();
                trigger.CommandText = """
                    CREATE TRIGGER reject_knowledge_import_audit
                    BEFORE INSERT ON audit_entries
                    WHEN NEW.event_type LIKE '%KnowledgeDocumentCreated'
                    BEGIN SELECT RAISE(ABORT, 'Injected import audit failure'); END;
                    """;
                trigger.ExecuteNonQuery();
            }

            await Assert.ThrowsAsync<SqliteException>(async () =>
                await scope.ServiceProvider.GetRequiredService<ICommandBus>()
                    .SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                        new(CallerContext(AttributionKind.Agent, "bundle-agent", DateTimeOffset.UtcNow))));
            Assert.Empty(await audit.ReadAllAsync());
            using var verification = new SqliteConnection($"Data Source={database.Path}");
            verification.Open();
            using var command = verification.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM knowledge_documents),
                    (SELECT COUNT(*) FROM knowledge_revisions),
                    (SELECT COUNT(*) FROM knowledge_changes),
                    (SELECT COUNT(*) FROM knowledge_indexing_jobs)
                """;
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(0, reader.GetInt32(0));
            Assert.Equal(0, reader.GetInt32(1));
            Assert.Equal(0, reader.GetInt32(2));
            Assert.Equal(0, reader.GetInt32(3));
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task ConceptWrites_PreserveUnknownMetadataHistoryAndOldReferences()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/write-lifecycle",
                "# Original",
                new Dictionary<string, JsonElement>
                {
                    ["customField"] = JsonSerializer.SerializeToElement("keep"),
                    ["verified"] = JsonSerializer.SerializeToElement(true)
                },
                "guidance",
                KnowledgeLifecycle.Stable,
                new MutationContext(actor, now)));
        Assert.True(created.IsSuccess, created.Error?.ToString());
        Assert.Equal(1, created.Value!.Revision);

        var duplicate = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/write-lifecycle",
                "# Duplicate",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                new MutationContext(actor, now.AddSeconds(1))));
        Assert.True(duplicate.IsFailure);

        var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value.Id,
                1,
                "# Updated",
                new Dictionary<string, JsonElement>
                {
                    ["title"] = JsonSerializer.SerializeToElement("Updated")
                },
                "guidance",
                KnowledgeLifecycle.Stable,
                new MutationContext(actor, now.AddMinutes(1))));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());
        Assert.Equal(2, updated.Value!.Revision);

        var moved = await commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value.Id,
                2,
                "concept:custom/moved-lifecycle",
                new MutationContext(actor, now.AddMinutes(2))));
        Assert.True(moved.IsSuccess, moved.Error?.ToString());
        Assert.Equal(3, moved.Value!.Revision);

        var current = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("concept:custom/write-lifecycle"));
        Assert.True(current.IsSuccess);
        Assert.Equal("concept:custom/moved-lifecycle", current.Value!.Reference);
        Assert.True(current.Value.Metadata.TryGetProperty("customField", out var customField));
        Assert.Equal("keep", customField.GetString());
        Assert.False(current.Value.Metadata.TryGetProperty("verified", out _));

        var legacyAudits = (await scope.ServiceProvider.GetRequiredService<IAuditLog>().ReadAllAsync())
            .Where(entry => entry.AggregateId == created.Value.Id)
            .ToArray();
        Assert.Equal(3, legacyAudits.Length);
        Assert.All(legacyAudits, entry =>
        {
            Assert.Equal(actor, entry.ActorId?.Value);
            Assert.Equal(Cylon.Domain.CallerAttribution.UnknownLegacy(), entry.Attribution);
        });

        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("Updated", KnowledgeSearchMode.Keyword));
        Assert.True(search.IsSuccess);
        Assert.Contains(search.Value!.Results, result =>
            result.Reference == "concept:custom/moved-lifecycle" && result.Revision == 3);
        var staleKeyword = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("Original", KnowledgeSearchMode.Keyword));
        Assert.True(staleKeyword.IsSuccess);
        Assert.Empty(staleKeyword.Value!.Results);

        var oldRevision = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("concept:custom/write-lifecycle", Revision: 1));
        Assert.True(oldRevision.IsSuccess);
        Assert.Equal("# Original", oldRevision.Value!.Markdown);

        var history = await queries.GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
            new GetKnowledgeHistoryQuery("concept:custom/moved-lifecycle"));
        Assert.True(history.IsSuccess);
        Assert.Equal([3, 2, 1], history.Value!.Items.Select(item => item.Revision));
        Assert.All(history.Value.Items, item => Assert.Equal(actor.ToString("D"), item.Actor));
        Assert.All(history.Value.Items, item =>
        {
            Assert.Equal(AttributionKind.Unknown, item.Attribution.Kind);
            Assert.Null(item.Attribution.Label);
            Assert.Equal(AttributionSource.Legacy, item.Attribution.Source);
        });

        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM audit_entries WHERE aggregate_type = 'KnowledgeDocument'),
                (SELECT COUNT(*) FROM work_items),
                (SELECT state FROM knowledge_indexing_jobs WHERE document_id = $id ORDER BY requested_at DESC LIMIT 1)
            """;
        command.Parameters.AddWithValue("$id", created.Value.Id.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(3, reader.GetInt32(0));
        Assert.Equal(0, reader.GetInt32(1));
        Assert.Equal("pending", reader.GetString(2));
    }

    [Fact]
    public async Task DocumentRangeContinuation_UsesTheOriginalRevisionAfterAnUpdate()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var now = DateTimeOffset.UtcNow;
        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/range-continuation",
                "# Original\nold-2\nold-3\nold-4\nold-5",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                new MutationContext(Guid.NewGuid(), now)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        var firstPage = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery(
                "concept:custom/range-continuation",
                FirstLine: 1,
                LastLine: 2));
        Assert.True(firstPage.IsSuccess, firstPage.Error?.ToString());
        Assert.Equal(1, firstPage.Value!.Revision);
        Assert.Equal("# Original\nold-2", firstPage.Value.Markdown);
        Assert.NotNull(firstPage.Value.ContinuationToken);

        var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value!.Id,
                1,
                "# Updated\nnew-2\nnew-3\nnew-4\nnew-5",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                new MutationContext(Guid.NewGuid(), now.AddMinutes(1))));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());

        var secondPage = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery(
                "concept:custom/range-continuation",
                ContinuationToken: firstPage.Value.ContinuationToken));
        Assert.True(secondPage.IsSuccess, secondPage.Error?.ToString());
        Assert.Equal(1, secondPage.Value!.Revision);
        Assert.Equal(3, secondPage.Value.FirstLine);
        Assert.Equal("old-3\nold-4\nold-5", secondPage.Value.Markdown);

        var mismatchedRevision = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery(
                "concept:custom/range-continuation",
                Revision: 2,
                ContinuationToken: firstPage.Value.ContinuationToken));
        Assert.True(mismatchedRevision.IsFailure);

        var malformedToken = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery(
                "concept:custom/range-continuation",
                ContinuationToken: "not-a-token"));
        Assert.True(malformedToken.IsFailure);

        var invalidRange = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery(
                "concept:custom/range-continuation",
                LastLine: 2,
                ContinuationToken: firstPage.Value.ContinuationToken));
        Assert.True(invalidRange.IsFailure);
    }

    [Fact]
    public async Task SourceImpact_ReturnsDirectEvidenceAndBoundedDownstreamPaths()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-impact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "direct.md"),
                "---\ntitle: Direct\nresource: source:src/Example.cs\n---\n# Direct\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "candidate.md"),
                "---\ntitle: Candidate\n---\n# Candidate\n[Direct](direct.md)\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

            var incoming = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:direct", KnowledgeRelationshipDirection.Incoming));
            Assert.Contains(incoming.Value!.Items, edge =>
                edge.FromReference == "concept:candidate"
                && edge.ToReference == "concept:direct"
                && edge.IsResolved);
            var outgoing = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:direct"));
            Assert.Contains(
                outgoing.Value!.Items,
                edge => edge.ToReference == "source:src/Example.cs" && edge.Relation == "derived_from");

            var impact = await queries.GetAsync<GetKnowledgeSourceImpactQuery, KnowledgeSourceImpactResponse>(
                new GetKnowledgeSourceImpactQuery("source:src/Example.cs", MaxDepth: 1));

            Assert.True(impact.IsSuccess, impact.Error?.ToString());
            Assert.Equal(
                "concept:direct",
                Assert.Single(impact.Value!.DirectEvidence).FromReference);
            var candidate = Assert.Single(impact.Value.DownstreamCandidates);
            Assert.Equal("concept:candidate", candidate.Reference);
            Assert.Equal(1, candidate.Depth);
            Assert.Equal(
                ["concept:candidate", "concept:direct"],
                candidate.EvidencePath.Select(edge => edge.FromReference));
            Assert.Equal(
                ["concept:direct", "source:src/Example.cs"],
                candidate.EvidencePath.Select(edge => edge.ToReference));
            Assert.True(impact.Value.IsComplete);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task RelationshipQueries_PreserveDirectionEvidenceTiesAndSnapshotPaging()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, knowledgePath: "absent-knowledge");
        using var scope = provider.CreateScope();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target"));

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO knowledge_changes(
                    sequence, operation, reference, revision, change_kind, changed_at
                ) VALUES (100, 'seed', 'concept:target', 1, 'content', '2026-01-01');
                INSERT INTO knowledge_edges VALUES
                    ('00000000-0000-0000-0000-000000000001', 'concept:a', 'concept:target',
                     'derived_from', 'markdown', 'concept:a', 2, 'a.md:7', 'A', NULL, NULL, 1, '2026-01-01'),
                    ('00000000-0000-0000-0000-000000000002', 'concept:b', 'concept:target',
                     'derived_from', 'markdown', 'concept:b', 3, 'b.md:11', 'B', NULL, NULL, 1, '2026-01-01'),
                    ('00000000-0000-0000-0000-000000000003', 'concept:target', 'concept:z',
                     'derived_from', 'markdown', 'concept:target', 1, 'z-first.md:1', 'first', NULL, NULL, 1, '2026-01-01'),
                    ('00000000-0000-0000-0000-000000000004', 'concept:target', 'concept:z',
                     'derived_from', 'markdown', 'concept:target', 1, 'z-second.md:1', 'second', NULL, NULL, 1, '2026-01-01')
                ;
                INSERT INTO knowledge_edge_history(
                    history_id, edge_id, from_ref, to_ref, relation, origin, evidence_ref,
                    evidence_revision, evidence_location, context, anchor, original_target,
                    resolved, created_at, archived_at
                ) VALUES
                    (7, '00000000-0000-0000-0000-000000000001', 'concept:a', 'concept:target',
                     'derived_from', 'markdown', 'concept:a', 2, 'a.md:7', 'A', NULL, NULL, 1,
                     '2026-01-01', '2026-01-02T00:00:00.0000000+00:00'),
                    (8, '00000000-0000-0000-0000-000000000002', 'concept:b', 'concept:target',
                     'derived_from', 'markdown', 'concept:b', 3, 'b.md:11', 'B', NULL, NULL, 1,
                     '2026-01-01', '2026-01-03T00:00:00.0000000+00:00')
                """;
            seed.ExecuteNonQuery();
        }

        var first = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1));
        Assert.True(first.IsSuccess, first.Error?.ToString());
        var firstEdge = Assert.Single(first.Value!.Items);
        Assert.Equal("concept:a", firstEdge.FromReference);
        Assert.Equal("a.md:7", firstEdge.EvidenceLocation);
        Assert.Equal(2, firstEdge.EvidenceRevision);
        Assert.Equal(100L, first.Value.Snapshot);

        var second = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1,
                ContinuationToken: first.Value.ContinuationToken));
        Assert.Equal("concept:b", Assert.Single(second.Value!.Items).FromReference);
        Assert.Equal(first.Value.Snapshot, second.Value.Snapshot);

        var incoming = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target", KnowledgeRelationshipDirection.Incoming));
        Assert.Equal(["concept:a", "concept:b"], incoming.Value!.Items.Select(edge => edge.FromReference));
        var outgoing = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target", Relation: "derived_from", PageSize: 1));
        Assert.Equal("z-first.md:1", Assert.Single(outgoing.Value!.Items).EvidenceLocation);
        var path = await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:target", "concept:z", MaxDepth: 1));
        Assert.Equal("z-first.md:1", Assert.Single(path.Value!.Edges).EvidenceLocation);
        var historyFirst = await queries.GetAsync<
            GetKnowledgeRelationshipHistoryQuery,
            KnowledgeRelationshipHistoryPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1));
        var archived = Assert.Single(historyFirst.Value!.Items);
        Assert.Equal("b.md:11", archived.Relationship.EvidenceLocation);
        Assert.Equal(DateTimeOffset.Parse("2026-01-03T00:00:00.0000000+00:00"), archived.ArchivedAt);
        var historySecond = await queries.GetAsync<
            GetKnowledgeRelationshipHistoryQuery,
            KnowledgeRelationshipHistoryPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1,
                ContinuationToken: historyFirst.Value.ContinuationToken));
        Assert.Equal("a.md:7", Assert.Single(historySecond.Value!.Items).Relationship.EvidenceLocation);
        Assert.Equal(historyFirst.Value.Snapshot, historySecond.Value.Snapshot);

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var advance = connection.CreateCommand();
            advance.CommandText = """
                INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
                VALUES ('indexing', 'concept:target', 1, 'indexing', '2026-01-02')
                """;
            advance.ExecuteNonQuery();
            advance.CommandText = "SELECT MAX(sequence) FROM knowledge_changes";
            Assert.Equal(101L, advance.ExecuteScalar());
        }

        var stale = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1,
                ContinuationToken: first.Value.ContinuationToken));
        Assert.True(stale.IsFailure);
        var staleHistory = await queries.GetAsync<
            GetKnowledgeRelationshipHistoryQuery,
            KnowledgeRelationshipHistoryPage>(
            new("concept:target", KnowledgeRelationshipDirection.Both, PageSize: 1,
                ContinuationToken: historyFirst.Value.ContinuationToken));
        Assert.True(staleHistory.IsFailure);
    }

    [Fact]
    public async Task RelationshipSnapshot_SeesRawChangeSequenceWithinTheActiveTransaction()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, knowledgePath: "absent-knowledge");
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var result = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    "concept:custom/transaction-snapshot",
                    "# Transaction snapshot",
                    new Dictionary<string, JsonElement>(),
                    "Guideline",
                    KnowledgeLifecycle.Stable,
                    CallerContext(AttributionKind.Agent, "test", DateTimeOffset.UtcNow)),
                cancellationToken);
            Assert.True(created.IsSuccess, created.Error?.ToString());

            var page = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new("concept:custom/transaction-snapshot"),
                cancellationToken);
            Assert.True(page.IsSuccess, page.Error?.ToString());
            return page.Value!.Snapshot.ToResult();
        });

        Assert.True(result.IsSuccess, result.Error?.ToString());
        Assert.Equal(1L, result.Value);
    }

    [Fact]
    public async Task ConceptWrite_RollsBackDocumentHistoryAuditAndIndexingTogether()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var create = new CreateKnowledgeConceptCommand(
            "concept:custom/rolled-back",
            "# Must roll back",
            new Dictionary<string, JsonElement>(),
            "guidance",
            KnowledgeLifecycle.Stable,
            new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow));

        var transaction = await unitOfWork.ExecuteAsync(async cancellationToken =>
        {
            var result = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                create,
                cancellationToken);
            Assert.True(result.IsSuccess, result.Error?.ToString());
            return Error.Validation("Force transaction rollback.").ToFailureResult<Unit>();
        });

        Assert.True(transaction.IsFailure);
        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM knowledge_documents WHERE reference = 'concept:custom/rolled-back'),
                (SELECT COUNT(*) FROM knowledge_revisions),
                (SELECT COUNT(*) FROM knowledge_changes),
                (SELECT COUNT(*) FROM knowledge_indexing_jobs),
                (SELECT COUNT(*) FROM audit_entries WHERE aggregate_type = 'KnowledgeDocument')
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0, reader.GetInt32(0));
        Assert.Equal(0, reader.GetInt32(1));
        Assert.Equal(0, reader.GetInt32(2));
        Assert.Equal(0, reader.GetInt32(3));
        Assert.Equal(0, reader.GetInt32(4));
    }

    [Fact]
    public async Task ImportAndRead_PreservesDocumentTextAndSkipsIdenticalReimports()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);

        var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new ImportKnowledgeCommand(context));
        Assert.True(imported.IsSuccess, imported.Error?.ToString());
        Assert.Equal(0, imported.Value!.UnchangedDocuments);

        var read = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("concept:domain/work-item-versioning"));
        Assert.True(read.IsSuccess);
        Assert.Contains("The version changes once per unit of work.", read.Value!.Markdown);
        Assert.True(read.Value.IsComplete);

        var repeated = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new ImportKnowledgeCommand(context with { Now = context.Now.AddSeconds(1) }));
        Assert.True(repeated.IsSuccess);
        Assert.Equal(0, repeated.Value!.ImportedDocuments);
        Assert.Equal(0, repeated.Value.UpdatedDocuments);
        Assert.Equal(repeated.Value.UnchangedDocuments, imported.Value.ImportedDocuments);
    }

    [Fact]
    public async Task ListDocuments_UsesSnapshotBoundContinuation()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(new(context));

        var first = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new ListKnowledgeDocumentsQuery(PageSize: 1));
        Assert.True(first.IsSuccess);
        Assert.Single(first.Value!.Items);
        Assert.NotNull(first.Value.ContinuationToken);

        var second = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new ListKnowledgeDocumentsQuery(PageSize: 1, ContinuationToken: first.Value.ContinuationToken));
        Assert.True(second.IsSuccess);
        Assert.Single(second.Value!.Items);
        Assert.Equal(first.Value.Snapshot, second.Value.Snapshot);
        Assert.NotEqual(first.Value.Items[0].Reference, second.Value.Items[0].Reference);
    }

    [Fact]
    public async Task ListDocuments_PreservesBinaryPrefixPagingAndSnapshot()
    {
        using var database = new SqliteTestDatabase();
        var commandLog = new KnowledgeCommandLog();
        using var provider = CreateProvider(database.Path, interceptor: commandLog);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
        foreach (var reference in new[]
                 {
                     "concept:page/😀_b", "concept:page/😀_A", "concept:page/😀_a",
                     "concept:page/😀Xa", "concept:page/😀%a"
                 })
        {
            var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(reference, "# content\r\n", [], "guidance", KnowledgeLifecycle.Stable, context));
            Assert.True(created.IsSuccess, created.Error?.ToString());
        }

        commandLog.Commands.Clear();
        var first = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new("concept:page/😀_", 2));
        Assert.True(first.IsSuccess, first.Error?.ToString());
        Assert.Equal(["concept:page/😀_A", "concept:page/😀_a"], first.Value!.Items.Select(x => x.Reference));
        Assert.NotNull(first.Value.ContinuationToken);
        var listSql = Assert.Single(commandLog.Commands, command =>
            command.Contains("FROM \"knowledge_documents\"", StringComparison.Ordinal)
            && command.Contains("LIMIT", StringComparison.Ordinal));
        Assert.Contains("WHERE", listSql);
        Assert.Contains("substr(", listSql);
        Assert.Contains("length(", listSql);
        Assert.Contains("ORDER BY", listSql);
        Assert.Contains("COLLATE BINARY", listSql);
        Assert.Contains("OFFSET", listSql);
        var second = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new("concept:page/😀_", 2, first.Value.ContinuationToken));
        Assert.True(second.IsSuccess, second.Error?.ToString());
        Assert.Equal(["concept:page/😀_b"], second.Value!.Items.Select(x => x.Reference));
        Assert.Null(second.Value.ContinuationToken);

        var percent = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new("concept:page/😀%", 10));
        Assert.True(percent.IsSuccess, percent.Error?.ToString());
        Assert.Equal(["concept:page/😀%a"], percent.Value!.Items.Select(x => x.Reference));

        var added = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new("concept:page/😀_c", "# added", [], "guidance", KnowledgeLifecycle.Stable, context));
        Assert.True(added.IsSuccess, added.Error?.ToString());
        var stale = await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(
            new("concept:page/😀_", 2, first.Value.ContinuationToken));
        Assert.True(stale.IsFailure);
        Assert.True((await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(new(PageSize: 0))).IsFailure);
        Assert.True((await queries.GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(new(PageSize: 201))).IsFailure);
    }

    [Fact]
    public async Task LegacySource_ReadsExactDocumentRevisionAliasAndProjection()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new("concept:legacy/seed", "# legacy needle", [], "guidance", KnowledgeLifecycle.Stable,
                new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                UPDATE knowledge_documents
                SET reference = 'source:src/legacy.cs', kind = 'source', markdown = $markdown,
                    metadata = $metadata, raw_frontmatter = $frontmatter, concept_type = NULL,
                    updated_at = NULL, owner = 'source', content_hash = 'current-hash'
                WHERE id = $id;
                UPDATE knowledge_revisions
                SET reference = 'source:src/old.cs', markdown = $oldMarkdown, metadata = $metadata,
                    raw_frontmatter = $frontmatter, concept_type = NULL, content_hash = 'old-hash'
                WHERE document_id = $id;
                INSERT INTO knowledge_aliases(old_reference, document_id, created_at)
                VALUES ('source:src/old.cs', $id, '2020-01-02T03:04:05.0000000+00:00');
                INSERT INTO knowledge_source_documents(document_id, source_path, source_hash, refreshed_at, state)
                VALUES ($id, 'src/legacy.cs', 'source-hash', '2020-01-02T03:04:05.0000000+00:00', 'missing');
                """;
            seed.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
            seed.Parameters.AddWithValue("$markdown", "# legacy needle\r\nα\r\n");
            seed.Parameters.AddWithValue("$oldMarkdown", "# old needle\r\nβ\n");
            seed.Parameters.AddWithValue("$metadata", "{\"custom\":{\"value\":null},\"text\":\"λ\"}");
            seed.Parameters.AddWithValue("$frontmatter", "---\r\ntitle: Legacy\r\n---");
            seed.ExecuteNonQuery();
        }

        var current = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new("source:src/old.cs"));
        Assert.True(current.IsSuccess, current.Error?.ToString());
        Assert.Equal("source:src/legacy.cs", current.Value!.Reference);
        Assert.Equal("# legacy needle\r\nα\r\n", current.Value.Markdown);
        Assert.Equal("λ", current.Value.Metadata.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, current.Value.Metadata.GetProperty("custom").GetProperty("value").ValueKind);
        Assert.Null(current.Value.ConceptType);
        Assert.Null(current.Value.UpdatedAt);
        Assert.Equal("current-hash", current.Value.ContentHash);

        var historical = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new("source:src/old.cs", Revision: 1));
        Assert.True(historical.IsSuccess, historical.Error?.ToString());
        Assert.Equal("source:src/old.cs", historical.Value!.Reference);
        Assert.Equal("# old needle\r\nβ\n", historical.Value.Markdown);
        Assert.Equal("old-hash", historical.Value.ContentHash);
        var history = await queries.GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(new("source:src/old.cs"));
        Assert.True(history.IsSuccess, history.Error?.ToString());
        Assert.Equal("old-hash", Assert.Single(history.Value!.Items).ContentHash);
        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("needle", KnowledgeSearchMode.Literal));
        Assert.True(search.IsSuccess, search.Error?.ToString());
        Assert.Contains("source:missing", Assert.Single(search.Value!.Results).Warnings);
    }

    [Fact]
    public async Task LiteralSearchAndRelationships_PreservePunctuationAndSourceEvidence()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("_baseVersion", KnowledgeSearchMode.Literal));
        Assert.True(search.IsSuccess);
        var result = Assert.Single(search.Value!.Results);
        Assert.Equal("concept:domain/work-item-versioning", result.Reference);
        Assert.Contains("_baseVersion", result.Match);
        Assert.False(result.IsComplete);

        var relationships = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
            new GetKnowledgeRelationshipsQuery(
                "concept:domain/work-item-versioning",
                Relation: "derived_from"));
        Assert.True(relationships.IsSuccess);
        Assert.Contains(
            relationships.Value!.Items,
            item => item.ToReference == "source:src/Cylon.Domain/WorkItems/WorkItem.cs"
                && item.EvidenceRevision == result.Revision);

        var source = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("source:tasks/plan.md"));
        Assert.True(source.IsFailure);
    }

    [Fact]
    public async Task IndexingJobs_ClaimPublishAndUpdateTheCurrentDocumentAtomically()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var jobStore = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var claimed = await jobStore.ClaimNextAsync();
        Assert.True(claimed.IsSuccess);
        Assert.NotNull(claimed.Value);
        Assert.NotEmpty(claimed.Value!.Markdown);

        var zeroVector = await jobStore.PublishAsync(claimed.Value, "test-model", [0f, 0f]);
        Assert.True(zeroVector.IsFailure);

        var stalePublish = await jobStore.PublishAsync(
            claimed.Value with { Attempt = 0 },
            "test-model",
            [0.25f, -0.5f, 0.75f]);
        Assert.True(stalePublish.IsFailure);

        var beforePublish = ReadKnowledgeSnapshots(database.Path);
        var published = await jobStore.PublishAsync(
            claimed.Value,
            "test-model",
            [0.25f, -0.5f, 0.75f]);
        Assert.True(published.IsSuccess);
        var afterPublish = ReadKnowledgeSnapshots(database.Path);
        Assert.True(afterPublish.Browse > beforePublish.Browse);
        Assert.Equal(beforePublish.Content, afterPublish.Content);

        using var connection = new SqliteConnection($"Data Source={database.Path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.embedding_state, e.dimensions, e.vector, j.state
            FROM knowledge_documents d
            JOIN knowledge_embeddings e ON e.document_id = d.id AND e.revision = d.revision
            JOIN knowledge_indexing_jobs j ON j.id = $job_id
            WHERE d.id = $document_id
            """;
        command.Parameters.AddWithValue("$job_id", claimed.Value.Id.ToString("D"));
        command.Parameters.AddWithValue("$document_id", claimed.Value.DocumentId.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("ready", reader.GetString(0));
        Assert.Equal(3, reader.GetInt32(1));
        var expectedVector = new byte[3 * sizeof(float)];
        Buffer.BlockCopy(new[] { 0.25f, -0.5f, 0.75f }, 0, expectedVector, 0, expectedVector.Length);
        Assert.Equal(expectedVector, reader.GetFieldValue<byte[]>(2));
        Assert.Equal("completed", reader.GetString(3));
        reader.Close();

        using var metadata = connection.CreateCommand();
        metadata.CommandText = """
            SELECT key, value FROM knowledge_corpus_meta
            WHERE key IN ('embedding_model', 'embedding_dimensions')
            ORDER BY key
            """;
        using var metadataReader = metadata.ExecuteReader();
        Assert.True(metadataReader.Read());
        Assert.Equal("embedding_dimensions", metadataReader.GetString(0));
        Assert.Equal("3", metadataReader.GetString(1));
        Assert.True(metadataReader.Read());
        Assert.Equal("embedding_model", metadataReader.GetString(0));
        Assert.Equal("test-model", metadataReader.GetString(1));
        using var changes = connection.CreateCommand();
        changes.CommandText = """
            SELECT COUNT(*) FROM knowledge_changes
            WHERE operation = 'indexed' AND change_kind = 'indexing'
            """;
        Assert.True(Convert.ToInt32(changes.ExecuteScalar()) > 0);
    }

    [Fact]
    public async Task IndexingPublish_RollbackDoesNotLeakTrackedStateIntoLaterPublication()
    {
        using var database = new SqliteTestDatabase();
        var corpusPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-publish-rollback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(corpusPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "first.md"), "# First\n\nfirst source");
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "second.md"), "# Second\n\nsecond source");
            using var provider = CreateProvider(database.Path, knowledgePath: corpusPath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            var firstJob = (await jobs.ClaimNextAsync()).Value!;
            var secondJob = (await jobs.ClaimNextAsync()).Value!;

            using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER reject_index_change
                    BEFORE INSERT ON knowledge_changes
                    WHEN NEW.operation = 'indexed'
                    BEGIN SELECT RAISE(ABORT, 'rejected index change'); END
                    """;
                command.ExecuteNonQuery();
            }

            var exception = await Record.ExceptionAsync(async () =>
                await jobs.PublishAsync(firstJob, "first-model", [0.25f, 0.75f]));
            Assert.IsType<SqliteException>(exception);

            using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TRIGGER reject_index_change";
                command.ExecuteNonQuery();
            }

            var published = await jobs.PublishAsync(secondJob, "second-model", [0.5f, 0.5f]);
            Assert.True(published.IsSuccess);

            using var verificationScope = provider.CreateScope();
            _ = verificationScope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            using var verification = new SqliteConnection($"Data Source={database.Path};Pooling=False");
            verification.Open();
            using var check = verification.CreateCommand();
            check.CommandText = """
                SELECT j.id, j.state, d.embedding_state
                FROM knowledge_indexing_jobs j
                JOIN knowledge_documents d ON d.id = j.document_id
                WHERE j.id IN ($first_job, $second_job)
                ORDER BY j.id
                """;
            check.Parameters.AddWithValue("$first_job", firstJob.Id.ToString("D"));
            check.Parameters.AddWithValue("$second_job", secondJob.Id.ToString("D"));
            using var reader = check.ExecuteReader();
            var storedJobs = new Dictionary<string, (string JobState, string EmbeddingState)>();
            while (reader.Read())
                storedJobs.Add(reader.GetString(0), (reader.GetString(1), reader.GetString(2)));
            Assert.Equal(2, storedJobs.Count);
            Assert.Equal(("processing", "processing"), storedJobs[firstJob.Id.ToString("D")]);
            Assert.Equal(("completed", "ready"), storedJobs[secondJob.Id.ToString("D")]);
            reader.Close();

            using var vectors = verification.CreateCommand();
            vectors.CommandText = """
                SELECT document_id, revision, model, dimensions, vector, content_hash
                FROM knowledge_embeddings
                WHERE document_id IN ($first_document, $second_document)
                """;
            vectors.Parameters.AddWithValue("$first_document", firstJob.DocumentId.ToString("D"));
            vectors.Parameters.AddWithValue("$second_document", secondJob.DocumentId.ToString("D"));
            using var vectorReader = vectors.ExecuteReader();
            Assert.True(vectorReader.Read());
            Assert.Equal(secondJob.DocumentId.ToString("D"), vectorReader.GetString(0));
            Assert.Equal(secondJob.Revision, vectorReader.GetInt32(1));
            Assert.Equal("second-model", vectorReader.GetString(2));
            Assert.Equal(2, vectorReader.GetInt32(3));
            var expectedVector = new byte[2 * sizeof(float)];
            Buffer.BlockCopy(new[] { 0.5f, 0.5f }, 0, expectedVector, 0, expectedVector.Length);
            Assert.Equal(expectedVector, vectorReader.GetFieldValue<byte[]>(4));
            Assert.Equal(secondJob.ContentHash, vectorReader.GetString(5));
            Assert.False(vectorReader.Read());

            using var metadata = verification.CreateCommand();
            metadata.CommandText = "SELECT key, value FROM knowledge_corpus_meta ORDER BY key";
            using var metadataReader = metadata.ExecuteReader();
            Assert.True(metadataReader.Read());
            Assert.Equal("embedding_dimensions", metadataReader.GetString(0));
            Assert.Equal("2", metadataReader.GetString(1));
            Assert.True(metadataReader.Read());
            Assert.Equal("embedding_model", metadataReader.GetString(0));
            Assert.Equal("second-model", metadataReader.GetString(1));
            Assert.False(metadataReader.Read());

            using var changes = verification.CreateCommand();
            changes.CommandText = """
                SELECT reference, revision, change_kind FROM knowledge_changes
                WHERE operation = 'indexed'
                """;
            using var changeReader = changes.ExecuteReader();
            Assert.True(changeReader.Read());
            Assert.Equal(ReadDocumentReference(database.Path, secondJob.DocumentId), changeReader.GetString(0));
            Assert.Equal(secondJob.Revision, changeReader.GetInt32(1));
            Assert.Equal("indexing", changeReader.GetString(2));
            Assert.False(changeReader.Read());
        }
        finally
        {
            Directory.Delete(corpusPath, recursive: true);
        }
    }

    [Fact]
    public async Task IndexingPublish_RejectsAClaimForANewerDocumentRevision()
    {
        using var database = new SqliteTestDatabase();
        var corpusPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-revision-{Guid.NewGuid():N}");
        Directory.CreateDirectory(corpusPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "revision.md"), "# Revision probe\n\noriginal text");
            using var provider = CreateProvider(database.Path, knowledgePath: corpusPath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            var job = (await jobs.ClaimNextAsync()).Value!;

            using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE knowledge_documents
                    SET revision = revision + 1, content_hash = 'new-revision-hash',
                        embedding_state = 'pending'
                    WHERE id = $document_id
                    """;
                command.Parameters.AddWithValue("$document_id", job.DocumentId.ToString("D"));
                Assert.Equal(1, command.ExecuteNonQuery());
            }

            var stalePublish = await jobs.PublishAsync(job, "test-model", [0.25f, 0.75f]);
            Assert.True(stalePublish.IsFailure);

            using var verification = new SqliteConnection($"Data Source={database.Path};Pooling=False");
            verification.Open();
            using var check = verification.CreateCommand();
            check.CommandText = """
                SELECT revision, embedding_state,
                       (SELECT COUNT(*) FROM knowledge_embeddings WHERE document_id = $document_id),
                       (SELECT state FROM knowledge_indexing_jobs WHERE id = $job_id)
                FROM knowledge_documents WHERE id = $document_id
                """;
            check.Parameters.AddWithValue("$document_id", job.DocumentId.ToString("D"));
            check.Parameters.AddWithValue("$job_id", job.Id.ToString("D"));
            using var reader = check.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(job.Revision + 1, reader.GetInt32(0));
            Assert.Equal("pending", reader.GetString(1));
            Assert.Equal(0, reader.GetInt32(2));
            Assert.Equal("processing", reader.GetString(3));
        }
        finally
        {
            Directory.Delete(corpusPath, recursive: true);
        }
    }

    [Fact]
    public async Task ConceptNoOps_DoNotAdvanceRevisionOrRefreshSearchAndIndexState()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/no-op",
                "# No-op",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(AttributionKind.Agent, "test", DateTimeOffset.UtcNow)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value!.Id,
                1,
                "# No-op",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(AttributionKind.Agent, "test", DateTimeOffset.UtcNow.AddMinutes(1))));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());
        Assert.Equal(1, updated.Value!.Revision);

        var moved = await commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value.Id,
                1,
                "concept:custom/no-op",
                CallerContext(AttributionKind.Agent, "test", DateTimeOffset.UtcNow.AddMinutes(2))));
        Assert.True(moved.IsSuccess, moved.Error?.ToString());
        Assert.Equal(1, moved.Value!.Revision);

        using var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM knowledge_revisions WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_changes WHERE reference = 'concept:custom/no-op'),
                (SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_documents_fts WHERE document_id = $id)
            """;
        command.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal(1, reader.GetInt32(1));
        Assert.Equal(1, reader.GetInt32(2));
        Assert.Equal(1, reader.GetInt32(3));
    }

    [Fact]
    public async Task ConceptMoveAuditFailure_RollsBackDocumentGraphAliasFtsAndIndexingEffects()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var now = DateTimeOffset.UtcNow;
        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/audit-rollback",
                "# Originalterm",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(AttributionKind.Agent, "test", now)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        string originalJobId;
        int originalJobRevision;
        using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
        {
            connection.Open();
            using var readJob = connection.CreateCommand();
            readJob.CommandText = """
                SELECT id, revision, state FROM knowledge_indexing_jobs WHERE document_id = $id
                """;
            readJob.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
            using var originalJobReader = readJob.ExecuteReader();
            Assert.True(originalJobReader.Read());
            originalJobId = originalJobReader.GetString(0);
            originalJobRevision = originalJobReader.GetInt32(1);
            Assert.Equal("pending", originalJobReader.GetString(2));
            Assert.False(originalJobReader.Read());
        }

        using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at)
                VALUES ($id, 'concept:custom/audit-rollback', 'concept:custom/missing',
                    'link', 'markdown', 'concept:custom/audit-rollback', 1,
                    NULL, 'test', NULL, NULL, 0, $created_at);
                CREATE TRIGGER reject_concept_audit BEFORE INSERT ON audit_entries
                WHEN NEW.aggregate_type = 'KnowledgeDocument'
                BEGIN SELECT RAISE(ABORT, 'Injected concept audit failure'); END;
                """;
            seed.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            seed.Parameters.AddWithValue("$created_at", now.ToString("O"));
            seed.ExecuteNonQuery();
        }

        await Assert.ThrowsAsync<SqliteException>(() =>
            commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    created.Value!.Id,
                    1,
                    "concept:custom/audit-rollback-moved",
                    CallerContext(AttributionKind.Agent, "test", now.AddMinutes(1)))));

        var current = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
            new GetKnowledgeDocumentQuery("concept:custom/audit-rollback"));
        Assert.True(current.IsSuccess, current.Error?.ToString());
        Assert.Equal(1, current.Value!.Revision);
        Assert.Equal("concept:custom/audit-rollback", current.Value.Reference);
        Assert.Equal("# Originalterm", current.Value.Markdown);

        using var verify = new SqliteConnection($"Data Source={database.Path};Pooling=False");
        verify.Open();
        using var command = verify.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM knowledge_revisions WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_edges WHERE evidence_ref = 'concept:custom/audit-rollback'),
                (SELECT COUNT(*) FROM knowledge_edge_history WHERE evidence_ref = 'concept:custom/audit-rollback'),
                (SELECT COUNT(*) FROM knowledge_aliases WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_changes WHERE reference IN
                    ('concept:custom/audit-rollback', 'concept:custom/audit-rollback-moved')),
                (SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_indexing_jobs
                    WHERE document_id = $id AND id = $job_id AND revision = $job_revision AND state = 'pending'),
                (SELECT COUNT(*) FROM knowledge_documents_fts WHERE document_id = $id),
                (SELECT COUNT(*) FROM knowledge_documents_fts
                    WHERE document_id = $id AND reference = 'concept:custom/audit-rollback'),
                (SELECT COUNT(*) FROM knowledge_documents_fts
                    WHERE document_id = $id AND reference = 'concept:custom/audit-rollback-moved'),
                (SELECT COUNT(*) FROM audit_entries WHERE aggregate_type = 'KnowledgeDocument'
                    AND aggregate_id = $id)
            """;
        command.Parameters.AddWithValue("$id", created.Value!.Id.ToString("D"));
        command.Parameters.AddWithValue("$job_id", originalJobId);
        command.Parameters.AddWithValue("$job_revision", originalJobRevision);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal(1, reader.GetInt32(1));
        Assert.Equal(0, reader.GetInt32(2));
        Assert.Equal(0, reader.GetInt32(3));
        Assert.Equal(1, reader.GetInt32(4));
        Assert.Equal(1, reader.GetInt32(5));
        Assert.Equal(1, reader.GetInt32(6));
        Assert.Equal(1, reader.GetInt32(7));
        Assert.Equal(1, reader.GetInt32(8));
        Assert.Equal(0, reader.GetInt32(9));
        Assert.Equal(1, reader.GetInt32(10));
    }

    [Fact]
    public async Task IndexingProcessor_ReleasesClaimTransactionBeforeEmbeddingInference()
    {
        using var database = new SqliteTestDatabase();
        var corpusPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-inference-{Guid.NewGuid():N}");
        Directory.CreateDirectory(corpusPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "first.md"), "# First\n\nfirst source");
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "second.md"), "# Second\n\nsecond source");
            IKnowledgeIndexingJobStore? jobs = null;
            KnowledgeIndexingJob? inferenceClaim = null;
            var embeddingService = new CallbackEmbeddingService(async cancellationToken =>
            {
                var claim = await jobs!.ClaimNextAsync(cancellationToken);
                Assert.True(claim.IsSuccess);
                inferenceClaim = claim.Value;
            });
            using var provider = CreateProvider(
                database.Path,
                embeddingService,
                corpusPath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

            var processor = new KnowledgeIndexingProcessor(jobs, embeddingService);
            var processed = await processor.ProcessNextAsync();

            Assert.True(processed.IsSuccess, processed.Error?.ToString());
            Assert.True(processed.Value);
            Assert.NotNull(inferenceClaim);
        }
        finally
        {
            Directory.Delete(corpusPath, recursive: true);
        }
    }

    [Fact]
    public async Task IndexingClaims_AreExclusiveAcrossScopesAndRejectStalePublication()
    {
        using var database = new SqliteTestDatabase();
        var corpusPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-claim-{Guid.NewGuid():N}");
        Directory.CreateDirectory(corpusPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "claim.md"), "# Claim probe\n\nzirconium claim");
            using var provider = CreateProvider(database.Path, knowledgePath: corpusPath);
            using var firstScope = provider.CreateScope();
            using var secondScope = provider.CreateScope();
            var commands = firstScope.ServiceProvider.GetRequiredService<ICommandBus>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

            var firstJobs = firstScope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            var secondJobs = secondScope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            var competingClaims = await Task.WhenAll(
                Task.Run(() => firstJobs.ClaimNextAsync()),
                Task.Run(() => secondJobs.ClaimNextAsync()));

            Assert.All(competingClaims, claim => Assert.True(claim.IsSuccess));
            var original = Assert.Single(competingClaims, claim => claim.Value is not null).Value!;
            Assert.Single(competingClaims, claim => claim.Value is null);
            Assert.Equal(1, original.Attempt);

            using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE knowledge_indexing_jobs
                    SET started_at = '2000-01-01T00:00:00.0000000+00:00'
                    WHERE id = $id
                    """;
                command.Parameters.AddWithValue("$id", original.Id.ToString("D"));
                Assert.Equal(1, command.ExecuteNonQuery());
            }

            var retry = (await secondJobs.ClaimNextAsync()).Value!;
            Assert.Equal(original.Id, retry.Id);
            Assert.Equal(2, retry.Attempt);

            var stalePublish = await firstJobs.PublishAsync(original, "test-model", [0.25f, 0.75f]);
            Assert.True(stalePublish.IsFailure);
            var published = await secondJobs.PublishAsync(retry, "test-model", [0.25f, 0.75f]);
            Assert.True(published.IsSuccess);

            using var verification = new SqliteConnection($"Data Source={database.Path};Pooling=False");
            verification.Open();
            using var check = verification.CreateCommand();
            check.CommandText = """
                SELECT d.embedding_state, j.state, COUNT(e.document_id)
                FROM knowledge_documents d
                JOIN knowledge_indexing_jobs j ON j.document_id = d.id
                LEFT JOIN knowledge_embeddings e ON e.document_id = d.id AND e.revision = d.revision
                WHERE j.id = $id
                GROUP BY d.embedding_state, j.state
                """;
            check.Parameters.AddWithValue("$id", retry.Id.ToString("D"));
            using var reader = check.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("ready", reader.GetString(0));
            Assert.Equal("completed", reader.GetString(1));
            Assert.Equal(1, reader.GetInt32(2));
        }
        finally
        {
            Directory.Delete(corpusPath, recursive: true);
        }
    }

    [Fact]
    public async Task FailedIndexing_RetriesTwiceThenMarksTheDocumentUnavailableToSemanticSearch()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var jobStore = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var claim = (await jobStore.ClaimNextAsync()).Value!;
        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_indexing_jobs SET state = 'stale'
                WHERE id <> $id AND state = 'pending'
                """;
            command.Parameters.AddWithValue("$id", claim.Id.ToString("D"));
            command.ExecuteNonQuery();
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.Equal(attempt, claim.Attempt);
            var failed = await jobStore.FailAsync(claim, "Local model unavailable.");
            Assert.True(failed.IsSuccess);
            using var connection = new SqliteConnection($"Data Source={database.Path}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT j.state, d.embedding_state
                FROM knowledge_indexing_jobs j
                JOIN knowledge_documents d ON d.id = j.document_id
                WHERE j.id = $id
                """;
            command.Parameters.AddWithValue("$id", claim.Id.ToString("D"));
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(attempt < 3 ? "pending" : "failed", reader.GetString(0));
            Assert.Equal(attempt < 3 ? "pending" : "failed", reader.GetString(1));
            reader.Close();
            connection.Close();
            if (attempt < 3)
                claim = (await jobStore.ClaimNextAsync()).Value!;
        }
    }

    [Fact]
    public async Task AbandonedIndexingJob_ExhaustsItsRetryLimitAfterHostInterruption()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
        var abandoned = (await jobs.ClaimNextAsync()).Value!;

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_indexing_jobs
                SET attempts = 3, started_at = '2000-01-01T00:00:00.0000000+00:00'
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", abandoned.Id.ToString("D"));
            command.ExecuteNonQuery();
        }

        await jobs.ClaimNextAsync();

        using var verification = new SqliteConnection($"Data Source={database.Path}");
        verification.Open();
        using var check = verification.CreateCommand();
        check.CommandText = """
            SELECT j.state, d.embedding_state
            FROM knowledge_indexing_jobs j
            JOIN knowledge_documents d ON d.id = j.document_id
            WHERE j.id = $id
            """;
        check.Parameters.AddWithValue("$id", abandoned.Id.ToString("D"));
        using var reader = check.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("failed", reader.GetString(0));
        Assert.Equal("failed", reader.GetString(1));
    }

    [Fact]
    public async Task AbandonedIndexingRecovery_BoundsReadsAndRecoversLargeBacklogsInBatches()
    {
        using var database = new SqliteTestDatabase();
        var corpusPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-recovery-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(corpusPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(corpusPath, "recovery.md"), "# Recovery\n\nrecovery source");
            var commandLog = new KnowledgeCommandLog();
            using var provider = CreateProvider(
                database.Path,
                knowledgePath: corpusPath,
                interceptor: commandLog);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            var claimed = (await jobs.ClaimNextAsync()).Value!;

            using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                using var seedTransaction = connection.BeginTransaction();
                command.Transaction = seedTransaction;
                command.CommandText = """
                    UPDATE knowledge_indexing_jobs
                    SET state = 'processing', attempts = 3,
                        started_at = '2000-01-01T00:00:00.0000000+00:00'
                    WHERE id = $id;
                    """;
                command.Parameters.AddWithValue("$id", claimed.Id.ToString("D"));
                Assert.Equal(1, command.ExecuteNonQuery());

                command.Parameters.Clear();
                command.CommandText = """
                    INSERT INTO knowledge_indexing_jobs(
                        id, document_id, revision, content_hash, state, attempts, requested_at, started_at
                    )
                    VALUES (
                        $id, $document_id, $revision, $content_hash, 'processing', 3, $requested_at,
                        '2000-01-01T00:00:00.0000000+00:00'
                    )
                    """;
                for (var index = 0; index < 127; index++)
                {
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                    command.Parameters.AddWithValue("$document_id", claimed.DocumentId.ToString("D"));
                    command.Parameters.AddWithValue("$revision", claimed.Revision);
                    command.Parameters.AddWithValue("$content_hash", claimed.ContentHash);
                    command.Parameters.AddWithValue("$requested_at", DateTimeOffset.UtcNow.ToString("O"));
                    command.ExecuteNonQuery();
                }

                command.Parameters.Clear();
                command.CommandText = """
                    INSERT INTO knowledge_documents(
                        id, reference, kind, markdown, metadata, raw_frontmatter, concept_type,
                        lifecycle, revision, created_at, updated_at, content_hash, owner, embedding_state
                    )
                    VALUES (
                        $id, $reference, 'concept', '# Unrelated', '{}', '', 'guidance',
                        'stable', 1, $created_at, NULL, $content_hash, 'concept', 'pending'
                    )
                    """;
                var unrelatedDocuments = Enumerable.Range(0, 1024)
                    .Select(index => (Id: Guid.NewGuid().ToString("D"), Hash: $"unrelated-{index}"))
                    .ToArray();
                foreach (var (id, hash) in unrelatedDocuments)
                {
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("$id", id);
                    command.Parameters.AddWithValue("$reference", $"concept:unrelated/{id}");
                    command.Parameters.AddWithValue("$created_at", DateTimeOffset.UtcNow.ToString("O"));
                    command.Parameters.AddWithValue("$content_hash", hash);
                    command.ExecuteNonQuery();
                }

                using var activeJobInsert = connection.CreateCommand();
                activeJobInsert.Transaction = seedTransaction;
                activeJobInsert.CommandText = """
                    INSERT INTO knowledge_indexing_jobs(
                        id, document_id, revision, content_hash, state, attempts, requested_at, started_at
                    )
                    VALUES (
                        $id, $document_id, 1, $content_hash, 'processing', 1, $at, $at
                    )
                    """;
                var activeAt = DateTimeOffset.UtcNow.ToString("O");
                for (var index = 0; index < 20_000; index++)
                {
                    var document = unrelatedDocuments[index % unrelatedDocuments.Length];
                    activeJobInsert.Parameters.Clear();
                    activeJobInsert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                    activeJobInsert.Parameters.AddWithValue("$document_id", document.Id);
                    activeJobInsert.Parameters.AddWithValue("$content_hash", document.Hash);
                    activeJobInsert.Parameters.AddWithValue("$at", activeAt);
                    activeJobInsert.ExecuteNonQuery();
                }
                seedTransaction.Commit();
            }

            Assert.Equal(20_000, CountIndexingJobs(database.Path, "processing", 1));
            commandLog.Commands.Clear();
            commandLog.ExecutedCommands.Clear();
            var firstRecovery = await jobs.ClaimNextAsync();
            Assert.True(firstRecovery.IsSuccess);
            Assert.Null(firstRecovery.Value);
            Assert.InRange(commandLog.Commands.Count(command =>
                command.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)), 0, 4);
            var documentUpdate = Assert.Single(commandLog.ExecutedCommands, command =>
                command.CommandText.TrimStart().StartsWith(
                    "UPDATE \"knowledge_documents\"",
                    StringComparison.OrdinalIgnoreCase));
            var recoveryJobUpdate = Assert.Single(commandLog.ExecutedCommands, command =>
                command.CommandText.TrimStart().StartsWith(
                    "UPDATE \"knowledge_indexing_jobs\"",
                    StringComparison.OrdinalIgnoreCase));
            var changeFeedRead = Assert.Single(commandLog.ExecutedCommands, command =>
                command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("knowledge_documents", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("@abandonedDocumentIds", documentUpdate.CommandText, StringComparison.Ordinal);
            foreach (var command in new[] { documentUpdate, recoveryJobUpdate, changeFeedRead })
                Assert.Contains("@abandonedIds", command.CommandText, StringComparison.Ordinal);

            var postSelectionPlans = new[]
            {
                (
                    Name: "document UPDATE",
                    Statement: documentUpdate,
                    Indexes: new[]
                    {
                        "sqlite_autoindex_knowledge_documents_1",
                        "sqlite_autoindex_knowledge_indexing_jobs_1"
                    },
                    Tables: new[] { "knowledge_documents", "knowledge_indexing_jobs" }),
                (
                    Name: "job UPDATE",
                    Statement: recoveryJobUpdate,
                    Indexes: new[] { "sqlite_autoindex_knowledge_indexing_jobs_1" },
                    Tables: new[] { "knowledge_indexing_jobs" }),
                (
                    Name: "change-feed read",
                    Statement: changeFeedRead,
                    Indexes: new[]
                    {
                        "sqlite_autoindex_knowledge_indexing_jobs_1",
                        "sqlite_autoindex_knowledge_documents_1"
                    },
                    Tables: new[] { "knowledge_indexing_jobs", "knowledge_documents" })
            };
            var planFailures = new List<string>();
            foreach (var (name, statement, indexes, tables) in postSelectionPlans)
            {
                var plan = ExplainQueryPlan(database.Path, statement);
                var missingIndexes = indexes
                    .Where(index => !plan.Any(detail => detail.Contains(index, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var scannedTables = tables
                    .Select(table => (Table: table, Alias: ReadSqlAlias(statement.CommandText, table)))
                    .Where(table => plan.Any(detail =>
                        string.Equals(detail, $"SCAN {table.Alias}", StringComparison.OrdinalIgnoreCase)))
                    .Select(table => table.Table)
                    .ToArray();
                var usesJobStateIndex = plan.Any(detail =>
                    detail.Contains("knowledge_jobs_state", StringComparison.OrdinalIgnoreCase));
                if (missingIndexes.Length > 0 || scannedTables.Length > 0 || usesJobStateIndex)
                    planFailures.Add(
                        $"{name} missing [{string.Join(", ", missingIndexes)}], scanned [{string.Join(", ", scannedTables)}], state-index={usesJobStateIndex}: {string.Join(" | ", plan)}");
            }
            Assert.True(planFailures.Count == 0, string.Join(Environment.NewLine, planFailures));

            Assert.Equal(64, CountIndexingJobs(database.Path, "failed", 3));
            Assert.Equal(64, CountIndexingJobs(database.Path, "processing", 3));
            Assert.Equal(64, CountIndexingChanges(database.Path));
            Assert.Equal("failed", ReadDocumentEmbeddingState(database.Path, claimed.DocumentId));
            Assert.Equal(1024, CountUnrelatedDocuments(database.Path, "pending"));

            commandLog.Commands.Clear();
            commandLog.ExecutedCommands.Clear();
            var secondRecovery = await jobs.ClaimNextAsync();
            Assert.True(secondRecovery.IsSuccess);
            Assert.Null(secondRecovery.Value);
            Assert.InRange(commandLog.Commands.Count(command =>
                command.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)), 0, 4);
            Assert.Equal(128, CountIndexingJobs(database.Path, "failed", 3));
            Assert.Equal(0, CountIndexingJobs(database.Path, "processing", 3));
            Assert.Equal(128, CountIndexingChanges(database.Path));
        }
        finally
        {
            Directory.Delete(corpusPath, recursive: true);
        }
    }

    [Fact]
    public void SearchFtsMapping_SupportsTransactionalTypedWrites()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var assembly = typeof(SqliteDatabaseInitializer).Assembly;
        var contextType = assembly.GetType("Cylon.Infrastructure.Persistence.SqlitePersistenceContext")!;
        var rowType = assembly.GetType("Cylon.Infrastructure.Persistence.Models.KnowledgeFtsModel")!;
        var context = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
        var row = Activator.CreateInstance(rowType)!;
        foreach (var (name, value) in new Dictionary<string, object>
        {
            ["DocumentId"] = "probe", ["Reference"] = "concept:probe",
            ["Title"] = "probe", ["Description"] = "", ["Tags"] = "", ["Content"] = "zirconium", ["Metadata"] = "{}"
        })
            rowType.GetProperty(name)!.SetValue(row, value);

        using (var transaction = context.Database.BeginTransaction())
        {
            context.Add(row);
            context.SaveChanges();
            var firstRowId = (long)rowType.GetProperty("RowId")!.GetValue(row)!;
            Assert.NotEqual(0, firstRowId);
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.Transaction = context.Database.CurrentTransaction!.GetDbTransaction();
            command.CommandText = "SELECT count(*) FROM knowledge_documents_fts WHERE knowledge_documents_fts MATCH 'zirconium'";
            Assert.Equal(1L, command.ExecuteScalar());
            rowType.GetProperty("Content")!.SetValue(row, "hafnium");
            context.SaveChanges();
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "SELECT count(*) FROM knowledge_documents_fts WHERE knowledge_documents_fts MATCH 'hafnium'";
            Assert.Equal(1L, command.ExecuteScalar());
            context.Remove(row);
            context.SaveChanges();
            Assert.Equal(0L, command.ExecuteScalar());
            transaction.Rollback();
        }
    }

    [Fact]
    public async Task Search_ReadsRankedAndFilteredPagesWithCoverage()
    {
        using var database = new SqliteTestDatabase();
        var log = new KnowledgeCommandLog();
        using var provider = CreateProvider(database.Path, new FixedEmbeddingService([1f, 0f]), interceptor: log);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        foreach (var (reference, markdown, lifecycle) in new[]
        {
            ("concept:search/a", "# cobalt cobalt cobalt 100%_needle Æther", KnowledgeLifecycle.Stable),
            ("concept:search/b", "# cobalt detail", KnowledgeLifecycle.Stable),
            ("concept:search/c", "# cobalt detail", KnowledgeLifecycle.Draft),
            ("concept:other/d", "# cobalt detail", KnowledgeLifecycle.Stable)
        })
        {
            var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(reference, markdown, [], "guidance", lifecycle,
                    new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            Assert.True(created.IsSuccess, created.Error?.ToString());
        }

        for (var index = 0; index < 3; index++)
        {
            var job = (await jobs.ClaimNextAsync()).Value!;
            var reference = ReadDocumentReference(database.Path, job.DocumentId);
            await jobs.PublishAsync(job, "test-model", reference.EndsWith("/a") ? [1f, 0f] : [0f, 1f]);
        }

        foreach (var mode in new[] { KnowledgeSearchMode.Keyword, KnowledgeSearchMode.Semantic, KnowledgeSearchMode.Hybrid })
        {
            var query = new SearchKnowledgeQuery("cobalt", mode, PathPrefix: "concept:search/",
                ConceptType: "guidance", PageSize: 1);
            var first = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(query);
            Assert.True(first.IsSuccess, first.Error?.ToString());
            Assert.Equal("concept:search/a", first.Value!.Results[0].Reference);
            Assert.Equal(4, first.Value.Diagnostics.CorpusDocuments);
            Assert.Equal(4, first.Value.Diagnostics.KeywordIndexedDocuments);
            Assert.Equal(3, first.Value.Diagnostics.EmbeddingIndexedDocuments);
            Assert.Contains("pending_embeddings:1", first.Value.Diagnostics.Warnings);
            if (mode == KnowledgeSearchMode.Semantic)
                Assert.Equal(1d, first.Value.Results[0].Score!.Value, precision: 6);
            if (mode == KnowledgeSearchMode.Hybrid)
                Assert.Equal(2d / 61, first.Value.Results[0].Score!.Value, precision: 6);
            Assert.NotNull(first.Value.ContinuationToken);
            var second = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                query with { ContinuationToken = first.Value.ContinuationToken });
            Assert.True(second.IsSuccess, second.Error?.ToString());
            Assert.Equal("concept:search/b", second.Value!.Results[0].Reference);
            var third = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                query with { ContinuationToken = second.Value.ContinuationToken });
            Assert.True(third.IsSuccess, third.Error?.ToString());
            Assert.Equal("concept:search/c", third.Value!.Results[0].Reference);
            Assert.Null(third.Value.ContinuationToken);
            Assert.Equal(first.Value.Snapshot, second.Value.Snapshot);
            Assert.True((await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                query with { Text = "different", ContinuationToken = first.Value.ContinuationToken })).IsFailure);
        }

        var literal = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("100%_needle", KnowledgeSearchMode.Literal));
        Assert.True(literal.IsSuccess, literal.Error?.ToString());
        Assert.Equal("concept:search/a", Assert.Single(literal.Value!.Results).Reference);
        var wildcard = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("100%needle", KnowledgeSearchMode.Literal));
        Assert.Empty(wildcard.Value!.Results);
        var nonAscii = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("æther", KnowledgeSearchMode.Literal));
        Assert.Empty(nonAscii.Value!.Results);

        var escaped = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("cobalt OR \"neon\"", KnowledgeSearchMode.Keyword));
        Assert.True(escaped.IsSuccess, escaped.Error?.ToString());
        var ranked = log.ExecutedCommands.First(command =>
            command.CommandText.Contains("\"knowledge_documents_fts\"(")
            && command.CommandText.Contains("ORDER BY"));
        Assert.Contains("\"rank\"", ranked.CommandText);
        Assert.Contains("bm25()", ranked.Parameters.Values);
        Assert.Contains("COLLATE BINARY", ranked.CommandText);
        Assert.Contains("LIMIT", ranked.CommandText);
        Assert.Contains(log.ExecutedCommands, command =>
            command.CommandText.Contains("\"knowledge_documents_fts\"(")
            && command.Parameters.Values.Contains("\"cobalt\" OR \"OR\" OR \"neon\""));

        var stable = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("cobalt", KnowledgeSearchMode.Hybrid, PathPrefix: "concept:search/",
                ConceptType: "guidance", Lifecycle: KnowledgeLifecycle.Stable));
        Assert.Equal(new[] { "concept:search/a", "concept:search/b" },
            stable.Value!.Results.Select(result => result.Reference));

        using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_embeddings SET dimensions = 3, vector = zeroblob(12)
                WHERE document_id = (SELECT id FROM knowledge_documents WHERE reference = 'concept:search/c')
                """;
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        var mismatch = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("cobalt", KnowledgeSearchMode.Semantic, PathPrefix: "concept:search/"));
        Assert.True(mismatch.IsSuccess, mismatch.Error?.ToString());
        Assert.Contains("embedding_dimension_mismatch:1", mismatch.Value!.Diagnostics.Warnings);
        Assert.Contains("embedding_coverage:2/3", mismatch.Value.Diagnostics.Warnings);
        Assert.Equal(3, mismatch.Value.Diagnostics.EmbeddingIndexedDocuments);
    }

    [Fact]
    public async Task Search_UsesBinaryKeywordAndOrdinalVectorTieOrder()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, new FixedEmbeddingService([1f, 0f]));
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        var binaryFirst = "concept:tie/\uE000";
        var ordinalFirst = "concept:tie/\U0001F004";
        foreach (var reference in new[] { binaryFirst, ordinalFirst })
        {
            var result = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(reference, "# cobalt", [], "guidance", KnowledgeLifecycle.Stable,
                    new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            Assert.True(result.IsSuccess, result.Error?.ToString());
        }
        using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE knowledge_documents_fts
                SET reference = 'same', title = 'same', description = '', tags = '',
                    content = 'cobalt', metadata = '{}'
                """;
            command.ExecuteNonQuery();
        }
        for (var index = 0; index < 2; index++)
        {
            var job = (await jobs.ClaimNextAsync()).Value!;
            await jobs.PublishAsync(job, "test-model", [1f, 0f]);
        }
        var keyword = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("cobalt", KnowledgeSearchMode.Keyword));
        var semantic = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new("cobalt", KnowledgeSearchMode.Semantic));
        Assert.Equal(new[] { binaryFirst, ordinalFirst }, keyword.Value!.Results.Select(result => result.Reference));
        Assert.Equal(new[] { ordinalFirst, binaryFirst }, semantic.Value!.Results.Select(result => result.Reference));
    }

    [Fact]
    public async Task SemanticSearch_RanksCurrentEmbeddingsAndReportsTheirCoverage()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, new FixedEmbeddingService([0.25f, 0.75f]));
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
        var job = (await jobs.ClaimNextAsync()).Value!;
        await jobs.PublishAsync(job, "test-model", [0.25f, 0.75f]);

        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("version changes once per work unit", KnowledgeSearchMode.Semantic));

        Assert.True(search.IsSuccess);
        var result = Assert.Single(search.Value!.Results);
        Assert.Equal(job.DocumentId, ReadDocumentId(database.Path, result.Reference));
        Assert.Equal(KnowledgeSearchMode.Semantic, result.Mode);
        Assert.Equal(1d, result.Score!.Value, precision: 6);
        Assert.Equal(1, search.Value.Diagnostics.EmbeddingIndexedDocuments);
    }

    [Fact]
    public async Task HybridSearch_FusesKeywordAndSemanticRanks()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, new FixedEmbeddingService([0.25f, 0.75f]));
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        var jobs = scope.ServiceProvider.GetRequiredService<IKnowledgeIndexingJobStore>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
        var job = (await jobs.ClaimNextAsync()).Value!;
        await jobs.PublishAsync(job, "test-model", [0.25f, 0.75f]);

        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("title", KnowledgeSearchMode.Hybrid));

        Assert.True(search.IsSuccess);
        Assert.Contains(search.Value!.Results, result => result.Reference == ReadDocumentReference(
            database.Path, job.DocumentId));
        Assert.All(search.Value.Results, result => Assert.Equal(KnowledgeSearchMode.Hybrid, result.Mode));
        Assert.Equal(
            [KnowledgeSearchMode.Keyword, KnowledgeSearchMode.Semantic],
            search.Value.Diagnostics.ActiveModes);
    }

    [Fact]
    public async Task SemanticSearch_DoesNotFallBackWhenTheLocalModelFails()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, new FailingEmbeddingService());
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
            new SearchKnowledgeQuery("_baseVersion", KnowledgeSearchMode.Semantic));

        Assert.True(search.IsFailure);
    }

    [Fact]
    public async Task RelationshipPath_FindsTheShortestEvidenceBoundPath()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var path = await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new GetKnowledgePathQuery(
                "concept:domain/work-item-versioning",
                "source:src/Cylon.Domain/WorkItems/WorkItem.cs",
                Relation: "derived_from"));

        Assert.True(path.IsSuccess);
        Assert.Equal(
            ["concept:domain/work-item-versioning", "source:src/Cylon.Domain/WorkItems/WorkItem.cs"],
            path.Value!.References);
        Assert.Single(path.Value.Edges);
        Assert.True(path.Value.IsComplete);
    }

    [Theory]
    [InlineData(KnowledgeRelationshipDirection.Outgoing)]
    [InlineData(KnowledgeRelationshipDirection.Incoming)]
    [InlineData(KnowledgeRelationshipDirection.Both)]
    public async Task RelationshipPath_OrdersNeighborsWithOrdinalStringComparison(
        KnowledgeRelationshipDirection direction)
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, knowledgePath: "absent-knowledge");
        using var scope = provider.CreateScope();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:start", "concept:target", direction, MaxDepth: 2));

        var start = "concept:start";
        var target = "concept:target";
        var bmpNeighbor = "concept:branch-\uE000";
        var astralNeighbor = "concept:branch-\U00010000";
        var neighbors = new[] { bmpNeighbor, astralNeighbor };
        var edges = new List<(string Id, string From, string To, string? Location)>();
        for (var index = 0; index < neighbors.Length; index++)
        {
            var neighbor = neighbors[index];
            var branchLocation = neighbor == astralNeighbor ? "ordinal-first" : "binary-first";
            var firstFrom = direction == KnowledgeRelationshipDirection.Incoming ? neighbor : start;
            var firstTo = direction == KnowledgeRelationshipDirection.Incoming ? start : neighbor;
            var lastFrom = direction == KnowledgeRelationshipDirection.Incoming ? target : neighbor;
            var lastTo = direction == KnowledgeRelationshipDirection.Incoming ? neighbor : target;
            edges.Add(($"{index + 1:x8}-0000-0000-0000-000000000000", firstFrom, firstTo, branchLocation));
            edges.Add(($"{index + 3:x8}-0000-0000-0000-000000000000", lastFrom, lastTo, null));
        }

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at
                )
                VALUES ($id, $from, $to, 'related_to', 'markdown', 'concept:start', 1,
                        $location, '', NULL, NULL, 1, '2026-01-01')
                """;
            foreach (var edge in edges)
            {
                seed.Parameters.Clear();
                seed.Parameters.AddWithValue("$id", edge.Id);
                seed.Parameters.AddWithValue("$from", edge.From);
                seed.Parameters.AddWithValue("$to", edge.To);
                seed.Parameters.AddWithValue("$location", (object?)edge.Location ?? DBNull.Value);
                seed.ExecuteNonQuery();
            }
        }

        var path = await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new(start, target, direction, MaxDepth: 2));

        Assert.True(path.IsSuccess, path.Error?.ToString());
        Assert.True(path.Value!.IsComplete);
        Assert.Equal([start, astralNeighbor, target], path.Value.References);
        Assert.Equal("ordinal-first", path.Value.Edges[0].EvidenceLocation);
    }

    [Fact]
    public async Task RelationshipTraversal_FindsPathsPastBatchesAndBoundsSourceImpact()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, knowledgePath: "absent-knowledge");
        using var scope = provider.CreateScope();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:root", "concept:target", MaxDepth: 1));

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                WITH RECURSIVE edges(number) AS (
                    SELECT 0 UNION ALL SELECT number + 1 FROM edges WHERE number < 500
                )
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at
                )
                SELECT printf('%08d-0000-0000-0000-000000000000', number),
                       'concept:root',
                       CASE WHEN number = 500 THEN 'concept:target'
                            ELSE printf('concept:overflow/%03d', number) END,
                       'related_to', 'markdown', 'concept:root', 1, NULL, '', NULL, NULL, 1, '2026-01-01'
                FROM edges
                """;
            seed.ExecuteNonQuery();
        }

        var path = await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:root", "concept:target", MaxDepth: 1));

        Assert.True(path.IsSuccess, path.Error?.ToString());
        Assert.True(path.Value!.IsComplete);
        Assert.Equal(["concept:root", "concept:target"], path.Value.References);
        Assert.Single(path.Value.Edges);

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                WITH RECURSIVE edges(number) AS (
                    SELECT 0 UNION ALL SELECT number + 1 FROM edges WHERE number < 500
                )
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at
                )
                SELECT printf('%08d-0000-0000-0001-000000000000', number),
                       printf('concept:impact/%03d', number), 'source:src/Example.cs',
                       'derived_from', 'markdown', printf('concept:impact/%03d', number),
                       1, NULL, '', NULL, NULL, 1, '2026-01-01'
                FROM edges
                """;
            seed.ExecuteNonQuery();
        }

        var impact = await queries.GetAsync<GetKnowledgeSourceImpactQuery, KnowledgeSourceImpactResponse>(
            new("source:src/Example.cs"));
        Assert.True(impact.IsSuccess, impact.Error?.ToString());
        Assert.Equal(500, impact.Value!.DirectEvidence.Length);
        Assert.False(impact.Value.IsComplete);
    }

    [Fact]
    public async Task RelationshipPath_PreservesGuidTieOrderAcrossBatches()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path, knowledgePath: "absent-knowledge");
        using var scope = provider.CreateScope();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:root", "concept:target", MaxDepth: 1));

        using (var connection = new SqliteConnection($"Data Source={database.Path}"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                WITH RECURSIVE edges(number) AS (
                    SELECT 1 UNION ALL SELECT number + 1 FROM edges WHERE number < 500
                )
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at
                )
                SELECT printf('%08d-0000-0000-0000-000000000000', number),
                       'concept:root', 'concept:target', 'related_to', 'markdown',
                       'concept:root', 1, printf('edge-%03d', number), '', NULL, NULL, 1, '2026-01-01'
                FROM edges;
                INSERT INTO knowledge_edges VALUES
                    ('80000000-0000-0000-0000-000000000001', 'concept:root', 'concept:target',
                     'related_to', 'markdown', 'concept:root', 1, 'winner', '', NULL, NULL, 1, '2026-01-01')
                """;
            seed.ExecuteNonQuery();
        }

        var path = await queries.GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(
            new("concept:root", "concept:target", MaxDepth: 1));

        Assert.True(path.IsSuccess, path.Error?.ToString());
        Assert.True(path.Value!.IsComplete);
        Assert.Equal("edge-001", Assert.Single(path.Value.Edges).EvidenceLocation);
    }

    [Fact]
    public async Task BundleReader_RejectsMalformedYamlFlowValues()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-invalid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "invalid.md"),
                "---\ntitle: [unterminated\n---\n# Invalid\n");
            var reader = provider.GetRequiredService<IKnowledgeBundleReader>();

            var result = reader.Parse(new(Guid.NewGuid(), "knowledge",
                [new("invalid.md", await File.ReadAllTextAsync(Path.Combine(bundlePath, "invalid.md")))]), new());

            Assert.True(result.IsFailure);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task BundleReader_AcceptsYamlBlockScalars()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-block-scalar-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "block.md"),
                "---\ntitle: Block scalar\ndescription: |\n  This is valid YAML text.\n  This line has no mapping separator.\n---\n# Body\n");
            var result = provider.GetRequiredService<IKnowledgeBundleReader>().Parse(new(Guid.NewGuid(), "knowledge",
                [new("block.md", await File.ReadAllTextAsync(Path.Combine(bundlePath, "block.md")))]), new());

            Assert.True(result.IsSuccess, result.Error?.ToString());
            Assert.Single(result.Value!.Batch.Documents);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task ImportThenUpdate_PreservesFrontmatterTitleAndSearchMetadata()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-frontmatter-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "frontmatter.md"),
                "---\ntitle: Preserved Search Title\ndescription: retained description\ntags: retained-tag\n---\n# Original body\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
            var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(new(context));
            Assert.True(imported.IsSuccess, imported.Error?.ToString());

            var before = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
                new GetKnowledgeDocumentQuery("concept:frontmatter"));
            Assert.True(before.IsSuccess, before.Error?.ToString());
            var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    before.Value!.Id,
                    before.Value.Revision,
                    "# Updated body",
                    new Dictionary<string, JsonElement>(),
                    before.Value.ConceptType!,
                    before.Value.Lifecycle,
                    context with { Now = context.Now.AddMinutes(1) }));
            Assert.True(updated.IsSuccess, updated.Error?.ToString());

            var search = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                new SearchKnowledgeQuery("Preserved Search Title", KnowledgeSearchMode.Keyword));

            Assert.True(search.IsSuccess, search.Error?.ToString());
            var result = Assert.Single(search.Value!.Results);
            Assert.Equal("Preserved Search Title", result.Title);
            var descriptionSearch = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                new SearchKnowledgeQuery("retained description", KnowledgeSearchMode.Keyword));
            Assert.True(descriptionSearch.IsSuccess, descriptionSearch.Error?.ToString());
            Assert.Contains(descriptionSearch.Value!.Results, result =>
                result.Reference == "concept:frontmatter"
                && result.Title == "Preserved Search Title");
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task ImportProjectsAnchorOnlyMarkdownLinksToTheCurrentDocument()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-anchor-only-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "anchor.md"),
                "---\ntitle: Anchor\n---\n# Anchor\n[Jump to section](#section)\n## Section\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            Assert.True(imported.IsSuccess, imported.Error?.ToString());

            var relationships = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:anchor"));

            Assert.True(relationships.IsSuccess, relationships.Error?.ToString());
            var edge = Assert.Single(relationships.Value!.Items);
            Assert.Equal("concept:anchor", edge.ToReference);
            Assert.Equal("section", edge.Anchor);
            Assert.True(edge.IsResolved);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task Import_DoesNotProjectNeighboringSourceDocuments()
    {
        using var database = new SqliteTestDatabase();
        var repositoryPath = Path.Combine(AppContext.BaseDirectory, $"knowledge-source-anchor-{Guid.NewGuid():N}");
        var bundlePath = Path.Combine(repositoryPath, "knowledge");
        var docsPath = Path.Combine(repositoryPath, "docs");
        Directory.CreateDirectory(bundlePath);
        Directory.CreateDirectory(docsPath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "anchor-concept.md"),
                "---\ntitle: Anchor concept\n---\n# Anchor concept\n");
            await File.WriteAllTextAsync(
                Path.Combine(docsPath, "guide.md"),
                "# Guide\n[Jump to section](#section)\n## Section\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));
            Assert.True(imported.IsSuccess, imported.Error?.ToString());

            var relationships = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("source:docs/guide.md"));

            Assert.True(relationships.IsSuccess, relationships.Error?.ToString());
            Assert.Empty(relationships.Value!.Items);
            var source = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
                new("source:docs/guide.md"));
            Assert.True(source.IsFailure);
        }
        finally
        {
            Directory.Delete(repositoryPath, recursive: true);
        }
    }

    [Fact]
    public async Task Import_WhenMissingTargetAppears_RefreshesIncomingEdgeResolution()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-target-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "origin.md"),
                "---\ntitle: Origin\n---\n# Origin\n[Target](new-target.md)\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(new(context));
            var unresolved = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:origin"));
            Assert.False(Assert.Single(unresolved.Value!.Items).IsResolved);

            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "new-target.md"),
                "---\ntitle: Target\n---\n# Target\n");
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(context with { Now = context.Now.AddSeconds(1) }));

            var resolved = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:origin"));
            Assert.True(Assert.Single(resolved.Value!.Items).IsResolved);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task Update_WhenChangedDocumentRemovesAllLinks_DeletesStaleEdgesAndArchivesThem()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-removed-edges-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        var originPath = Path.Combine(bundlePath, "origin.md");
        try
        {
            await File.WriteAllTextAsync(originPath, "# Origin\n[Target](target.md)\n");
            await File.WriteAllTextAsync(Path.Combine(bundlePath, "target.md"), "# Target\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var now = DateTimeOffset.UtcNow;
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), now)));

            await File.WriteAllTextAsync(originPath, "# Origin without links\n");
            var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(ReadDocumentId(database.Path, "concept:origin"), 1, "# Origin without links\n",
                    new Dictionary<string, JsonElement>(), "Concept", KnowledgeLifecycle.Stable,
                    new MutationContext(Guid.NewGuid(), now.AddMinutes(1))));
            Assert.True(updated.IsSuccess, updated.Error?.ToString());

            var relationships = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:origin"));
            Assert.Empty(relationships.Value!.Items);
            using var connection = new SqliteConnection($"Data Source={database.Path}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM knowledge_edge_history
                WHERE evidence_ref = 'concept:origin' AND to_ref = 'concept:target'
                """;
            Assert.Equal(1L, command.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task Update_ReprojectsRelationshipsAndPreservesPreviousEvidence()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-write-edges-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "origin.md"),
                "---\ntitle: Origin\n---\n# Origin\n[Target](target.md)\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "target.md"),
                "---\ntitle: Target\n---\n# Target\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var now = DateTimeOffset.UtcNow;
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), now)));

            var before = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:origin"));
            Assert.Equal("concept:target", Assert.Single(before.Value!.Items).ToReference);

            var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    ReadDocumentId(database.Path, "concept:origin"),
                    1,
                    "# Origin without a link\n",
                    new Dictionary<string, JsonElement>(),
                    "Concept",
                    KnowledgeLifecycle.Stable,
                    new MutationContext(Guid.NewGuid(), now.AddMinutes(1))));
            Assert.True(updated.IsSuccess, updated.Error?.ToString());

            var after = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:origin"));
            Assert.Empty(after.Value!.Items);

            using var connection = new SqliteConnection($"Data Source={database.Path}");
            connection.Open();
            using var historyCommand = connection.CreateCommand();
            historyCommand.CommandText = """
                SELECT to_ref, evidence_revision
                FROM knowledge_edge_history
                WHERE evidence_ref = 'concept:origin'
                """;
            using var historyReader = historyCommand.ExecuteReader();
            Assert.True(historyReader.Read());
            Assert.Equal("concept:target", historyReader.GetString(0));
            Assert.Equal(1, historyReader.GetInt32(1));
            Assert.False(historyReader.Read());
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task Update_ArchivesEdgesInBoundedBatchesAndPreservesStorageOrder()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var now = DateTimeOffset.UtcNow;
        var created = await commands.SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                "concept:custom/batched-edges",
                "# Original",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(AttributionKind.Agent, "test", now)));
        Assert.True(created.IsSuccess, created.Error?.ToString());

        var edgeIds = Enumerable.Range(0, 70).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        string[] baselineOrder;
        using (var connection = new SqliteConnection($"Data Source={database.Path};Pooling=False"))
        {
            connection.Open();
            using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO knowledge_edges(
                    id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                    evidence_location, context, anchor, original_target, resolved, created_at)
                VALUES ($id, $reference, 'concept:custom/missing', 'link', 'markdown', $reference, 1,
                    NULL, 'test', NULL, NULL, 0, $created_at)
                """;
            var idParameter = seed.Parameters.Add("$id", SqliteType.Text);
            seed.Parameters.AddWithValue("$reference", "concept:custom/batched-edges");
            var createdAtParameter = seed.Parameters.Add("$created_at", SqliteType.Text);
            foreach (var edgeId in edgeIds)
            {
                idParameter.Value = edgeId;
                createdAtParameter.Value = now.ToString("O");
                seed.ExecuteNonQuery();
            }

            using var baseline = connection.CreateCommand();
            baseline.CommandText = """
                SELECT id FROM knowledge_edges
                WHERE evidence_ref = $reference OR from_ref = $reference
                """;
            baseline.Parameters.AddWithValue("$reference", "concept:custom/batched-edges");
            using var reader = baseline.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
                rows.Add(reader.GetString(0));
            baselineOrder = rows.ToArray();
        }

        var updated = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
            new(
                created.Value!.Id,
                1,
                "# Updated",
                new Dictionary<string, JsonElement>(),
                "guidance",
                KnowledgeLifecycle.Stable,
                CallerContext(AttributionKind.Agent, "test", now.AddMinutes(1))));
        Assert.True(updated.IsSuccess, updated.Error?.ToString());

        using var verify = new SqliteConnection($"Data Source={database.Path};Pooling=False");
        verify.Open();
        using var history = verify.CreateCommand();
        history.CommandText = """
            SELECT edge_id FROM knowledge_edge_history
            WHERE evidence_ref = 'concept:custom/batched-edges'
            ORDER BY history_id
            """;
        var archivedIds = new List<string>();
        using (var historyReader = history.ExecuteReader())
        {
            while (historyReader.Read())
                archivedIds.Add(historyReader.GetString(0));
        }
        Assert.Equal(70, archivedIds.Count);
        Assert.Equal(baselineOrder, archivedIds);
        using var remainingEdges = verify.CreateCommand();
        remainingEdges.CommandText = """
            SELECT COUNT(*) FROM knowledge_edges
            WHERE evidence_ref = 'concept:custom/batched-edges'
            """;
        Assert.Equal(0L, remainingEdges.ExecuteScalar());
    }

    [Fact]
    public async Task Move_RefreshesRelativeAndIncomingEdgesAndArchivesPriorEvidence()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-move-edges-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(bundlePath, "nested"));
        Directory.CreateDirectory(Path.Combine(bundlePath, "other"));
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "nested", "origin.md"),
                "---\ntitle: Origin\n---\n# Origin\n[Target](target.md)\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "nested", "target.md"),
                "---\ntitle: Nested target\n---\n# Nested target\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "other", "target.md"),
                "---\ntitle: Other target\n---\n# Other target\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "linker.md"),
                "---\ntitle: Linker\n---\n# Linker\n[Origin](nested/origin.md)\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var now = DateTimeOffset.UtcNow;
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), now)));

            var moved = await commands.SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(
                    ReadDocumentId(database.Path, "concept:nested/origin"),
                    1,
                    "concept:other/origin",
                    new MutationContext(Guid.NewGuid(), now.AddMinutes(1))));
            Assert.True(moved.IsSuccess, moved.Error?.ToString());

            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "nested", "origin.md"),
                "---\ntitle: Stale source\n---\n# Stale source\n");
            await File.WriteAllTextAsync(
                Path.Combine(bundlePath, "linker.md"),
                "---\ntitle: Linker\n---\n# Linker updated\n[Origin](nested/origin.md)\n");
            var updatedLinker = await commands.SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(
                new(ReadDocumentId(database.Path, "concept:linker"), 1,
                    "---\ntitle: Linker\n---\n# Linker updated\n[Origin](nested/origin.md)\n",
                    new Dictionary<string, JsonElement>(), "Concept", KnowledgeLifecycle.Stable,
                    new MutationContext(Guid.NewGuid(), now.AddMinutes(2))));
            Assert.True(updatedLinker.IsSuccess, updatedLinker.Error?.ToString());
            await File.WriteAllTextAsync(Path.Combine(bundlePath, "linker.md"),
                "---\ntitle: Linker\n---\n# Linker\n[Origin](nested/origin.md)\n");
            var imported = await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(new MutationContext(Guid.NewGuid(), now.AddMinutes(2))));
            Assert.True(imported.IsFailure);

            var current = await queries.GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(
                new GetKnowledgeDocumentQuery("concept:other/origin"));
            Assert.Contains("# Origin\n[Target](target.md)", current.Value!.Markdown);
            Assert.DoesNotContain("Stale source", current.Value.Markdown);

            var outgoing = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery("concept:other/origin"));
            Assert.Equal("concept:other/target", Assert.Single(outgoing.Value!.Items).ToReference);
            var incoming = await queries.GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(
                new GetKnowledgeRelationshipsQuery(
                    "concept:other/origin",
                    KnowledgeRelationshipDirection.Incoming));
            var incomingEdge = Assert.Single(incoming.Value!.Items);
            Assert.Equal("concept:linker", incomingEdge.FromReference);
            Assert.Equal("concept:other/origin", incomingEdge.ToReference);
            Assert.True(incomingEdge.IsResolved);

            var historyFirst = await queries.GetAsync<GetKnowledgeRelationshipHistoryQuery, KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:nested/origin",
                    KnowledgeRelationshipDirection.Both,
                    PageSize: 1));
            Assert.True(historyFirst.IsSuccess, historyFirst.Error?.ToString());
            Assert.NotNull(historyFirst.Value!.ContinuationToken);
            var historySecond = await queries.GetAsync<GetKnowledgeRelationshipHistoryQuery, KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:nested/origin",
                    KnowledgeRelationshipDirection.Both,
                    PageSize: 1,
                    ContinuationToken: historyFirst.Value.ContinuationToken));
            Assert.True(historySecond.IsSuccess, historySecond.Error?.ToString());
            Assert.Equal(historyFirst.Value.Snapshot, historySecond.Value!.Snapshot);
            var historicalEdges = historyFirst.Value.Items
                .Concat(historySecond.Value.Items)
                .Select(item => item.Relationship)
                .ToArray();
            Assert.Equal(2, historicalEdges.Length);
            Assert.Contains(historicalEdges, item =>
                item.FromReference == "concept:nested/origin"
                && item.ToReference == "concept:nested/target");
            Assert.Contains(historicalEdges, item =>
                item.FromReference == "concept:linker"
                && item.ToReference == "concept:nested/origin");

            var mismatchedHistory = await queries.GetAsync<
                GetKnowledgeRelationshipHistoryQuery,
                KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:linker",
                    KnowledgeRelationshipDirection.Both,
                    PageSize: 1,
                    ContinuationToken: historyFirst.Value.ContinuationToken));
            Assert.True(mismatchedHistory.IsFailure);
            var mismatchedDirection = await queries.GetAsync<
                GetKnowledgeRelationshipHistoryQuery,
                KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:nested/origin",
                    KnowledgeRelationshipDirection.Outgoing,
                    PageSize: 1,
                    ContinuationToken: historyFirst.Value.ContinuationToken));
            Assert.True(mismatchedDirection.IsFailure);
            var mismatchedRelation = await queries.GetAsync<
                GetKnowledgeRelationshipHistoryQuery,
                KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:nested/origin",
                    KnowledgeRelationshipDirection.Both,
                    Relation: "unrelated",
                    PageSize: 1,
                    ContinuationToken: historyFirst.Value.ContinuationToken));
            Assert.True(mismatchedRelation.IsFailure);
            var mismatchedPageSize = await queries.GetAsync<
                GetKnowledgeRelationshipHistoryQuery,
                KnowledgeRelationshipHistoryPage>(
                new GetKnowledgeRelationshipHistoryQuery(
                    "concept:nested/origin",
                    KnowledgeRelationshipDirection.Both,
                    PageSize: 2,
                    ContinuationToken: historyFirst.Value.ContinuationToken));
            Assert.True(mismatchedPageSize.IsFailure);

            using var connection = new SqliteConnection($"Data Source={database.Path}");
            connection.Open();
            using var historyCommand = connection.CreateCommand();
            historyCommand.CommandText = """
                SELECT COUNT(*) FROM knowledge_edge_history
                WHERE from_ref = 'concept:nested/origin' OR to_ref = 'concept:nested/origin'
                """;
            Assert.Equal(2L, historyCommand.ExecuteScalar());
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchContinuation_IsSnapshotBoundAndExhaustive()
    {
        using var database = new SqliteTestDatabase();
        var bundlePath = Path.Combine(AppContext.BaseDirectory, $"knowledge-search-{Guid.NewGuid():N}");
        Directory.CreateDirectory(bundlePath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(bundlePath, "one.md"), "# Needle one\n");
            await File.WriteAllTextAsync(Path.Combine(bundlePath, "two.md"), "# Needle two\n");
            using var provider = CreateProvider(database.Path, knowledgePath: bundlePath);
            using var scope = provider.CreateScope();
            var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
            var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
            var context = new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow);
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(new(context));

            var first = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                new SearchKnowledgeQuery("Needle", KnowledgeSearchMode.Literal, PageSize: 1));
            Assert.True(first.IsSuccess);
            Assert.NotNull(first.Value!.ContinuationToken);

            var second = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                new SearchKnowledgeQuery(
                    "Needle",
                    KnowledgeSearchMode.Literal,
                    PageSize: 1,
                    ContinuationToken: first.Value.ContinuationToken));
            Assert.True(second.IsSuccess);
            Assert.NotEqual(first.Value.Results[0].Reference, second.Value!.Results[0].Reference);
            Assert.Equal(first.Value.Snapshot, second.Value.Snapshot);

            await File.WriteAllTextAsync(Path.Combine(bundlePath, "three.md"), "# Needle three\n");
            await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
                new(context with { Now = context.Now.AddSeconds(1) }));
            var stale = await queries.GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(
                new SearchKnowledgeQuery(
                    "Needle",
                    KnowledgeSearchMode.Literal,
                    PageSize: 1,
                    ContinuationToken: first.Value.ContinuationToken));
            Assert.True(stale.IsFailure);
        }
        finally
        {
            Directory.Delete(bundlePath, recursive: true);
        }
    }

    [Fact]
    public async Task SharedSourceDiscovery_FindsConceptsThatCiteTheSameEvidence()
    {
        using var database = new SqliteTestDatabase();
        using var provider = CreateProvider(database.Path);
        using var scope = provider.CreateScope();
        var commands = scope.ServiceProvider.GetRequiredService<ICommandBus>();
        var queries = scope.ServiceProvider.GetRequiredService<IQueryBus>();
        await commands.SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(
            new(new MutationContext(Guid.NewGuid(), DateTimeOffset.UtcNow)));

        var related = await queries.GetAsync<GetKnowledgeSharedSourcesQuery, KnowledgeSharedSourcePage>(
            new GetKnowledgeSharedSourcesQuery("concept:domain/work-item-versioning"));

        Assert.True(related.IsSuccess);
        Assert.Contains(
            related.Value!.Items,
            item => item.SourceReference == "source:src/Cylon.Domain/WorkItems/WorkItem.cs"
                && item.RelatedReference == "concept:domain/work-item");
    }

    private static Guid ReadDocumentId(string databasePath, string reference)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM knowledge_documents WHERE reference = $reference";
        command.Parameters.AddWithValue("$reference", reference);
        return Guid.Parse((string)command.ExecuteScalar()!);
    }

    private static (long Browse, long Content) ReadKnowledgeSnapshots(string databasePath)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(MAX(sequence), 0),
                   COALESCE(MAX(CASE WHEN change_kind <> 'indexing' THEN sequence END), 0)
            FROM knowledge_changes
            """;
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static string ReadDocumentReference(string databasePath, Guid documentId)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT reference FROM knowledge_documents WHERE id = $id";
        command.Parameters.AddWithValue("$id", documentId.ToString("D"));
        return (string)command.ExecuteScalar()!;
    }

    private static int CountIndexingJobs(string databasePath, string state, int attempts)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM knowledge_indexing_jobs
            WHERE state = $state AND attempts = $attempts
            """;
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$attempts", attempts);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static string ReadDocumentEmbeddingState(string databasePath, Guid documentId)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT embedding_state FROM knowledge_documents WHERE id = $id";
        command.Parameters.AddWithValue("$id", documentId.ToString("D"));
        return (string)command.ExecuteScalar()!;
    }

    private static int CountUnrelatedDocuments(string databasePath, string embeddingState)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM knowledge_documents
            WHERE reference LIKE 'concept:unrelated/%' AND embedding_state = $state
            """;
        command.Parameters.AddWithValue("$state", embeddingState);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static int CountIndexingChanges(string databasePath)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM knowledge_changes
            WHERE operation = 'index_failed' AND change_kind = 'indexing'
            """;
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static string[] ExplainQueryPlan(string databasePath, CapturedCommand statement)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {statement.CommandText}";
        foreach (var (name, value) in statement.Parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        var details = new List<string>();
        while (reader.Read())
            details.Add(reader.GetString(3));
        return details.ToArray();
    }

    private static string ReadSqlAlias(string commandText, string tableName)
    {
        var marker = $"\"{tableName}\" AS \"";
        var aliasStart = commandText.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (aliasStart < 0)
            throw new InvalidOperationException($"The generated query does not alias {tableName}.");
        aliasStart += marker.Length;
        var aliasEnd = commandText.IndexOf('"', aliasStart);
        if (aliasEnd <= aliasStart)
            throw new InvalidOperationException($"The generated query has no alias for {tableName}.");
        return commandText[aliasStart..aliasEnd];
    }

    private static MutationContext CallerContext(
        AttributionKind kind,
        string label,
        DateTimeOffset now) =>
        MutationContext.ForCaller(
            new CallerAttribution(kind, label, AttributionSource.Caller),
            now);

    private static ServiceProvider CreateProvider(
        string databasePath,
        IKnowledgeEmbeddingService? embeddingService = null,
        string? knowledgePath = null,
        IInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services
            .AddApplicationFrameworkServices()
            .AddApplicationFrameworkMiddleware()
            .AddCommandHandlersFromAssembly(typeof(PreviewKnowledgeImportHandler).Assembly)
            .AddQueryHandlersFromAssembly(typeof(GetKnowledgeDocumentHandler).Assembly)
            .AddEventHandlersFromAssembly(typeof(AuditEventHandler).Assembly);
        services.AddScoped<IAfterCommitActions, AfterCommitActions>();
        if (interceptor is not null)
            services.AddSingleton(interceptor);
        services.AddScoped<ICommandHandler<ImportKnowledgeFixtureCommand, KnowledgeImportResponse>, ImportKnowledgeFixtureHandler>();
        if (embeddingService is not null)
            services.AddSingleton<IKnowledgeEmbeddingService>(embeddingService);
        services.AddSingleton(new KnowledgeCorpusOptions(
            knowledgePath ?? Path.Combine(RepositoryRoot(), "knowledge")));
        services.AddSqlitePersistence(databasePath);
        return services.BuildServiceProvider();
    }

    private sealed class KnowledgeCommandLog : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public List<CapturedCommand> ExecutedCommands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            Capture(command);
            return result;
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Capture(command);
            return result;
        }

        private void Capture(DbCommand command)
        {
            var text = command.CommandText.TrimStart();
            if (!text.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && !text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase))
                return;
            ExecutedCommands.Add(new CapturedCommand(
                command.CommandText,
                command.Parameters.Cast<DbParameter>()
                    .ToDictionary(parameter => parameter.ParameterName, parameter => parameter.Value)));
        }
    }

    private sealed record CapturedCommand(string CommandText, IReadOnlyDictionary<string, object?> Parameters);

    private sealed class FixedEmbeddingService(float[] vector) : IKnowledgeEmbeddingService
    {
        public string Model => "test-model";

        public Task<Result<float[]>> EmbedAsync(
            string text,
            KnowledgeEmbeddingPurpose purpose,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(vector.ToResult());
    }

    private sealed class FailingEmbeddingService : IKnowledgeEmbeddingService
    {
        public string Model => "test-model";

        public Task<Result<float[]>> EmbedAsync(
            string text,
            KnowledgeEmbeddingPurpose purpose,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Error.System("Model unavailable.").ToFailureResult<float[]>());
    }

    private sealed class CallbackEmbeddingService(Func<CancellationToken, Task> callback) : IKnowledgeEmbeddingService
    {
        public string Model => "test-model";

        public async Task<Result<float[]>> EmbedAsync(
            string text,
            KnowledgeEmbeddingPurpose purpose,
            CancellationToken cancellationToken = default)
        {
            await callback(cancellationToken);
            return new[] { 0.25f, 0.75f }.ToResult();
        }
    }

    private static string RepositoryRoot() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
}
