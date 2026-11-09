using System.Globalization;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xin.Libs.Framework;
using Xin.Libs.Results;
using SqliteDbTransaction = Microsoft.Data.Sqlite.SqliteTransaction;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeCorpusStore(SqliteTransaction transaction) : IKnowledgeCorpusStore
{
    public Task<Result<KnowledgeImportResponse>> ImportAsync(
        KnowledgeImportBatch batch,
        KnowledgeMutationContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge imports require an active unit of work.")
                .ToFailureResult<KnowledgeImportResponse>());
        if (context is null || string.IsNullOrWhiteSpace(context.Actor)
            || context.Now == default || context.Now.Offset != TimeSpan.Zero)
            return Task.FromResult(Error.Validation("A knowledge import requires an actor and UTC timestamp.")
                .ToFailureResult<KnowledgeImportResponse>());

        var validation = ValidateBatch(batch);
        if (validation is not null)
            return Task.FromResult(validation.ToFailureResult<KnowledgeImportResponse>());

        var imported = 0;
        var updated = 0;
        var unchanged = 0;
        var changedReferences = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in batch.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = ReadDocument(document.Reference);
            if (existing is null)
            {
                var id = GuidFactory.New();
                InsertDocument(id, document, revision: 1, context.Now, updatedAt: null, "pending");
                InsertRevision(id, document, 1, context.Actor, context.Now, "imported");
                AddChange("imported", document.Reference, 1, "content", context.Now);
                AddIndexingJob(id, 1, document.ContentHash, context.Now);
                changedReferences.Add(document.Reference);
                imported++;
            }
            else if (!string.Equals(existing.ContentHash, document.ContentHash, StringComparison.Ordinal))
            {
                var revision = checked(existing.Revision + 1);
                UpdateDocument(existing.Id, document, revision, context.Now, "pending");
                InsertRevision(existing.Id, document, revision, context.Actor, context.Now, "updated");
                AddChange("updated", document.Reference, revision, "content", context.Now);
                AddIndexingJob(existing.Id, revision, document.ContentHash, context.Now);
                changedReferences.Add(document.Reference);
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        foreach (var reference in changedReferences)
            Execute("DELETE FROM knowledge_edges WHERE evidence_ref = $reference", ("$reference", reference));

        var unresolved = 0;
        var relationships = 0;
        foreach (var edge in batch.Edges.Where(edge => changedReferences.Contains(edge.FromReference)))
        {
            InsertEdge(edge, context.Now);
            relationships++;
            if (!edge.IsResolved)
                unresolved++;
        }

        foreach (var document in batch.Documents.Where(document => changedReferences.Contains(document.Reference)))
            RefreshFts(document);

        var snapshot = Snapshot();
        return Task.FromResult(new KnowledgeImportResponse(
            imported, updated, unchanged, relationships, unresolved, snapshot).ToResult());
    }

    public Task<Result<KnowledgeDocumentReadModel>> GetAsync(
        string reference,
        int? revision = null,
        int? firstLine = null,
        int? lastLine = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(reference))
            return Task.FromResult(Error.Validation("A namespaced knowledge reference is required.")
                .ToFailureResult<KnowledgeDocumentReadModel>());
        if ((firstLine.HasValue && firstLine.Value < 1)
            || (lastLine.HasValue && lastLine.Value < 1)
            || (firstLine.HasValue && lastLine.HasValue && lastLine.Value < firstLine.Value))
            return Task.FromResult(Error.Validation("Knowledge line ranges must be positive and ordered.")
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var current = ReadDocument(reference);
        if (current is null)
            return Task.FromResult(Error.NotFound("Knowledge document", reference)
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var snapshot = revision.HasValue
            ? ReadRevision(current.Id, revision.Value)
            : current;
        if (snapshot is null)
            return Task.FromResult(Error.NotFound("Knowledge revision", $"{reference}@{revision}")
                .ToFailureResult<KnowledgeDocumentReadModel>());

        var allLines = snapshot.Markdown.Split('\n');
        var first = firstLine ?? 1;
        var requestedLast = lastLine ?? (firstLine.HasValue ? first + 199 : allLines.Length);
        if (first > allLines.Length)
            return Task.FromResult(Error.Validation("The requested first line is beyond the document.")
                .ToFailureResult<KnowledgeDocumentReadModel>());
        var last = Math.Min(requestedLast, allLines.Length);
        var complete = first == 1 && last == allLines.Length;
        var markdown = complete
            ? snapshot.Markdown
            : string.Join('\n', allLines.Skip(first - 1).Take(last - first + 1));
        var metadata = JsonDocument.Parse(snapshot.MetadataJson).RootElement.Clone();
        var document = new KnowledgeDocumentReadModel(
            snapshot.Id,
            snapshot.Reference,
            Enum.Parse<KnowledgeDocumentType>(snapshot.Kind, ignoreCase: true),
            markdown,
            metadata,
            snapshot.ConceptType,
            Enum.Parse<KnowledgeLifecycle>(snapshot.Lifecycle, ignoreCase: true),
            snapshot.Revision,
            snapshot.ContentHash,
            snapshot.CreatedAt,
            snapshot.UpdatedAt,
            complete,
            first,
            last,
            complete || last >= allLines.Length ? null : (last + 1).ToString(CultureInfo.InvariantCulture),
            snapshot.IndexingState);
        return Task.FromResult(document.ToResult());
    }

    public Task<Result<KnowledgeDocumentPage>> ListAsync(
        string? pathPrefix,
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge page size must be between 1 and 200.")
                .ToFailureResult<KnowledgeDocumentPage>());
        var offset = 0;
        var snapshot = Snapshot();
        if (continuationToken is not null)
        {
            if (!TryDecodeContinuation(continuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The knowledge continuation token is invalid.")
                    .ToFailureResult<KnowledgeDocumentPage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during enumeration.")
                    .ToFailureResult<KnowledgeDocumentPage>());
        }

        var prefix = string.IsNullOrWhiteSpace(pathPrefix) ? null : pathPrefix;
        using var command = CreateCommand("""
            SELECT id, reference, kind, concept_type, lifecycle, revision, content_hash, embedding_state
            FROM knowledge_documents
            WHERE ($prefix IS NULL OR substr(reference, 1, length($prefix)) = $prefix)
            ORDER BY reference COLLATE BINARY
            LIMIT $limit OFFSET $offset
            """);
        command.Parameters.AddWithValue("$prefix", (object?)prefix ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", pageSize + 1);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var items = new List<KnowledgeDocumentSummary>();
        var hasMore = false;
        while (reader.Read())
        {
            if (items.Count == pageSize)
            {
                hasMore = true;
                break;
            }
            items.Add(new KnowledgeDocumentSummary(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                Enum.Parse<KnowledgeDocumentType>(reader.GetString(2), true),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                Enum.Parse<KnowledgeLifecycle>(reader.GetString(4), true),
                reader.GetInt32(5),
                reader.GetString(6),
                reader.GetString(7)));
        }
        var next = hasMore ? EncodeContinuation(snapshot, offset + items.Count) : null;
        return Task.FromResult(new KnowledgeDocumentPage(items.ToArray(), snapshot, next).ToResult());
    }

    private Error? ValidateBatch(KnowledgeImportBatch batch)
    {
        if (batch is null || batch.Documents is null || batch.Edges is null)
            return Error.Validation("A knowledge import batch is required.");
        if (batch.Documents.Select(item => item.Reference).Distinct(StringComparer.Ordinal).Count() != batch.Documents.Length)
            return Error.Validation("A knowledge import cannot contain duplicate document references.");
        var references = new HashSet<string>(batch.Documents.Select(item => item.Reference), StringComparer.Ordinal);
        foreach (var document in batch.Documents)
        {
            if (!IsValidReference(document.Reference)
                || !Enum.TryParse<KnowledgeDocumentKind>(document.Kind, true, out var kind)
                || !Enum.IsDefined(kind)
                || !Enum.TryParse<KnowledgeDocumentLifecycle>(document.Lifecycle, true, out var lifecycle)
                || !Enum.IsDefined(lifecycle)
                || !IsValidJson(document.MetadataJson))
                return Error.Validation("A knowledge import document contains invalid metadata or identity.");
            var value = document.Reference["concept:".Length..];
            var reference = kind switch
            {
                KnowledgeDocumentKind.Index => KnowledgeReference.Index(value),
                KnowledgeDocumentKind.Log => KnowledgeReference.Log(value),
                _ => KnowledgeReference.Concept(value)
            };
            if (!reference.IsSuccess)
                return reference.Error;
        }
        if (batch.Edges.Any(edge => !references.Contains(edge.FromReference)
            || string.IsNullOrWhiteSpace(edge.ToReference)
            || string.IsNullOrWhiteSpace(edge.Relation)
            || string.IsNullOrWhiteSpace(edge.Origin)
            || string.IsNullOrWhiteSpace(edge.Context)))
            return Error.Validation("A knowledge import relationship contains invalid evidence.");
        return null;
    }

    private static bool IsValidJson(string value)
    {
        try
        {
            using var _ = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void InsertDocument(
        Guid id,
        KnowledgeImportDocument document,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt,
        string indexingState) =>
        Execute("""
            INSERT INTO knowledge_documents (
                id, reference, kind, markdown, metadata, raw_frontmatter, concept_type, lifecycle,
                revision, created_at, updated_at, content_hash, owner, embedding_state
            ) VALUES (
                $id, $reference, $kind, $markdown, $metadata, $frontmatter, $concept_type, $lifecycle,
                $revision, $created_at, $updated_at, $hash, 'concept', $state
            )
            """,
            ("$id", id.ToString("D")),
            ("$reference", document.Reference),
            ("$kind", document.Kind),
            ("$markdown", document.Markdown),
            ("$metadata", document.MetadataJson),
            ("$frontmatter", document.RawFrontmatter),
            ("$concept_type", (object?)document.ConceptType ?? DBNull.Value),
            ("$lifecycle", document.Lifecycle),
            ("$revision", revision),
            ("$created_at", Format(createdAt)),
            ("$updated_at", (object?)FormatOrNull(updatedAt) ?? DBNull.Value),
            ("$hash", document.ContentHash),
            ("$state", indexingState));

    private void UpdateDocument(Guid id, KnowledgeImportDocument document, int revision, DateTimeOffset now, string state) =>
        Execute("""
            UPDATE knowledge_documents SET
                markdown = $markdown, metadata = $metadata, raw_frontmatter = $frontmatter,
                concept_type = $concept_type, lifecycle = $lifecycle, revision = $revision,
                updated_at = $updated_at, content_hash = $hash, embedding_state = $state
            WHERE id = $id
            """,
            ("$markdown", document.Markdown),
            ("$metadata", document.MetadataJson),
            ("$frontmatter", document.RawFrontmatter),
            ("$concept_type", (object?)document.ConceptType ?? DBNull.Value),
            ("$lifecycle", document.Lifecycle),
            ("$revision", revision),
            ("$updated_at", Format(now)),
            ("$hash", document.ContentHash),
            ("$state", state),
            ("$id", id.ToString("D")));

    private void InsertRevision(
        Guid id,
        KnowledgeImportDocument document,
        int revision,
        string actor,
        DateTimeOffset changedAt,
        string operation) =>
        Execute("""
            INSERT INTO knowledge_revisions (
                document_id, revision, reference, markdown, metadata, raw_frontmatter, concept_type,
                lifecycle, content_hash, actor, changed_at, operation
            ) VALUES (
                $id, $revision, $reference, $markdown, $metadata, $frontmatter, $concept_type,
                $lifecycle, $hash, $actor, $changed_at, $operation
            )
            """,
            ("$id", id.ToString("D")),
            ("$revision", revision),
            ("$reference", document.Reference),
            ("$markdown", document.Markdown),
            ("$metadata", document.MetadataJson),
            ("$frontmatter", document.RawFrontmatter),
            ("$concept_type", (object?)document.ConceptType ?? DBNull.Value),
            ("$lifecycle", document.Lifecycle),
            ("$hash", document.ContentHash),
            ("$actor", actor),
            ("$changed_at", Format(changedAt)),
            ("$operation", operation));

    private void InsertEdge(KnowledgeImportEdge edge, DateTimeOffset createdAt) =>
        Execute("""
            INSERT INTO knowledge_edges (
                id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                evidence_location, context, anchor, original_target, resolved, created_at
            ) VALUES (
                $id, $from_ref, $to_ref, $relation, $origin, $evidence_ref, $revision,
                $location, $context, $anchor, $target, $resolved, $created_at
            )
            """,
            ("$id", GuidFactory.New().ToString("D")),
            ("$from_ref", edge.FromReference),
            ("$to_ref", edge.ToReference),
            ("$relation", edge.Relation),
            ("$origin", edge.Origin),
            ("$evidence_ref", edge.FromReference),
            ("$revision", ReadDocument(edge.FromReference)?.Revision ?? 1),
            ("$location", (object?)edge.Location ?? DBNull.Value),
            ("$context", edge.Context),
            ("$anchor", (object?)edge.Anchor ?? DBNull.Value),
            ("$target", (object?)edge.OriginalTarget ?? DBNull.Value),
            ("$resolved", edge.IsResolved ? 1 : 0),
            ("$created_at", Format(createdAt)));

    private void AddChange(string operation, string reference, int revision, string kind, DateTimeOffset now) =>
        Execute("""
            INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
            VALUES ($operation, $reference, $revision, $kind, $changed_at)
            """,
            ("$operation", operation),
            ("$reference", reference),
            ("$revision", revision),
            ("$kind", kind),
            ("$changed_at", Format(now)));

    private void AddIndexingJob(Guid id, int revision, string hash, DateTimeOffset now)
    {
        Execute("""
            INSERT INTO knowledge_indexing_jobs(
                id, document_id, revision, content_hash, state, requested_at
            ) VALUES ($id, $document_id, $revision, $hash, 'pending', $requested_at)
            """,
            ("$id", GuidFactory.New().ToString("D")),
            ("$document_id", id.ToString("D")),
            ("$revision", revision),
            ("$hash", hash),
            ("$requested_at", Format(now)));
    }

    private void RefreshFts(KnowledgeImportDocument document)
    {
        var id = ReadDocument(document.Reference)!.Id;
        Execute("DELETE FROM knowledge_documents_fts WHERE document_id = $id", ("$id", id.ToString("D")));
        Execute("""
            INSERT INTO knowledge_documents_fts(document_id, reference, title, description, tags, content, metadata)
            VALUES ($id, $reference, $title, $description, $tags, $content, $metadata)
            """,
            ("$id", id.ToString("D")),
            ("$reference", document.Reference),
            ("$title", document.Title),
            ("$description", document.Description),
            ("$tags", document.Tags),
            ("$content", document.Markdown),
            ("$metadata", document.RawFrontmatter));
    }

    private StoredDocument? ReadDocument(string reference)
    {
        using var command = CreateCommand("""
            SELECT d.id, d.reference, d.kind, d.markdown, d.metadata, d.raw_frontmatter, d.concept_type,
                   d.lifecycle, d.revision, d.content_hash, d.created_at, d.updated_at, d.embedding_state
            FROM knowledge_documents d
            LEFT JOIN knowledge_aliases a ON a.document_id = d.id
            WHERE d.reference = $reference OR a.old_reference = $reference
            LIMIT 1
            """);
        command.Parameters.AddWithValue("$reference", reference);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredDocument(reader) : null;
    }

    private StoredDocument? ReadRevision(Guid id, int revision)
    {
        using var command = CreateCommand("""
            SELECT d.id, r.reference, d.kind, r.markdown, r.metadata, r.raw_frontmatter, r.concept_type,
                   r.lifecycle, r.revision, r.content_hash, d.created_at, r.changed_at, d.embedding_state
            FROM knowledge_revisions r
            JOIN knowledge_documents d ON d.id = r.document_id
            WHERE d.id = $id AND r.revision = $revision
            """);
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$revision", revision);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredDocument(reader) : null;
    }

    private static StoredDocument ReadStoredDocument(SqliteDataReader reader) => new(
        Guid.Parse(reader.GetString(0)),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.GetString(7),
        reader.GetInt32(8),
        reader.GetString(9),
        DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture),
        reader.IsDBNull(11) ? null : DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture),
        reader.GetString(12));

    private bool IsValidReference(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || !reference.StartsWith("concept:", StringComparison.Ordinal))
            return false;
        var value = reference["concept:".Length..];
        return KnowledgeReference.Concept(value).IsSuccess
            || KnowledgeReference.Index(value).IsSuccess
            || KnowledgeReference.Log(value).IsSuccess;
    }

    private long Snapshot()
    {
        using var command = CreateCommand("SELECT COALESCE(MAX(sequence), 0) FROM knowledge_changes");
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = CreateCommand(sql);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    private SqliteCommand CreateCommand(string sql)
    {
        var command = ((SqliteConnection)transaction.Context.Database.GetDbConnection()).CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction.Transaction?.GetDbTransaction() as SqliteDbTransaction;
        return command;
    }

    private static string EncodeContinuation(long snapshot, int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}"));

    private static bool TryDecodeContinuation(string token, out long snapshot, out int offset)
    {
        snapshot = 0;
        offset = 0;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            return parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out snapshot)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset)
                && snapshot >= 0
                && offset >= 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    private static string? FormatOrNull(DateTimeOffset? value) => value.HasValue ? Format(value.Value) : null;

    private sealed record StoredDocument(
        Guid Id,
        string Reference,
        string Kind,
        string Markdown,
        string MetadataJson,
        string RawFrontmatter,
        string? ConceptType,
        string Lifecycle,
        int Revision,
        string ContentHash,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        string IndexingState);
}
