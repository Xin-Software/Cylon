using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cylon.Application;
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

internal sealed class SqliteKnowledgeCorpusStore(
    SqliteTransaction transaction,
    IKnowledgeBundleReader bundleReader,
    KnowledgeCorpusOptions corpusOptions)
    : IKnowledgeCorpusStore, IKnowledgeIndexingJobStore
{
    public Task<Result<KnowledgeDocument?>> LoadForMutationAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId == Guid.Empty)
            return Task.FromResult(Error.Validation("A knowledge document ID is required.")
                .ToFailureResult<KnowledgeDocument?>());

        var stored = ReadDocument(documentId);
        if (stored is null)
            return Task.FromResult(((KnowledgeDocument?)null).ToResult());

        var kind = Enum.Parse<KnowledgeDocumentKind>(stored.Kind, ignoreCase: true);
        var referenceValue = stored.Reference[(stored.Reference.IndexOf(':') + 1)..];
        var reference = kind switch
        {
            KnowledgeDocumentKind.Concept => KnowledgeReference.Concept(referenceValue),
            KnowledgeDocumentKind.Index => KnowledgeReference.Index(referenceValue),
            KnowledgeDocumentKind.Log => KnowledgeReference.Log(referenceValue),
            KnowledgeDocumentKind.Source => KnowledgeReference.RepositorySource(referenceValue),
            _ => Error.Validation("The stored knowledge document kind is invalid.")
                .ToFailureResult<KnowledgeReference>()
        };
        if (!reference.IsSuccessGetValue(out var parsedReference))
            return Task.FromResult(reference.Error.ToFailureResult<KnowledgeDocument?>());

        var metadata = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stored.MetadataJson);
        var documentResult = KnowledgeDocument.New(
            new KnowledgeDocumentId(stored.Id),
            parsedReference,
            kind,
            stored.Markdown,
            metadata,
            stored.ConceptType,
            Enum.Parse<KnowledgeDocumentLifecycle>(stored.Lifecycle, ignoreCase: true),
            stored.Revision,
            stored.CreatedAt,
            stored.UpdatedAt);
        return Task.FromResult(documentResult.IsSuccessGetValue(out var document)
            ? ((KnowledgeDocument?)document).ToResult()
            : documentResult.Error.ToFailureResult<KnowledgeDocument?>());
    }

    public Task<Result<KnowledgeDocumentWriteResponse>> CreateAsync(
        KnowledgeDocument document,
        string actor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var error = ValidateMutation(document, actor);
        if (error is not null)
            return Task.FromResult(error.ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge writes require an active unit of work.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (document.Kind != KnowledgeDocumentKind.Concept)
            return Task.FromResult(Error.Validation("Only knowledge concepts can be created through this operation.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (ReadDocument(document.Reference.ToString()) is not null)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{document.Reference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var importDocument = ToImportDocument(document);
        var projectedEdges = bundleReader.ProjectEdges(
            corpusOptions.BundlePath,
            importDocument,
            ReadKnownReferences());
        if (!projectedEdges.IsSuccessGetValue(out var edges))
            return Task.FromResult(projectedEdges.Error.ToFailureResult<KnowledgeDocumentWriteResponse>());
        try
        {
            InsertDocument(
                document.Id.Value,
                importDocument,
                document.Revision,
                document.CreatedAt,
                document.UpdatedAt,
                RequiresEmbedding(importDocument) ? "pending" : "not_applicable");
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{document.Reference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        }
        InsertRevision(
            document.Id.Value,
            importDocument,
            document.Revision,
            actor,
            document.CreatedAt,
            "created");
        AddChange("created", document.Reference.ToString(), document.Revision, "content", document.CreatedAt);
        QueueIndexingJob(document.Id.Value, document.Revision, importDocument, document.CreatedAt);
        RefreshFts(importDocument);
        Execute("UPDATE knowledge_edges SET resolved = 1 WHERE to_ref = $reference",
            ("$reference", document.Reference.ToString()));
        foreach (var edge in edges)
            InsertEdge(edge, document.CreatedAt);
        return Task.FromResult(ToWriteResponse(document, importDocument.ContentHash).ToResult());
    }

    public Task<Result<KnowledgeDocumentWriteResponse>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string operation,
        string actor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var error = ValidateMutation(document, actor);
        if (error is not null)
            return Task.FromResult(error.ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge writes require an active unit of work.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (document.Kind != KnowledgeDocumentKind.Concept)
            return Task.FromResult(Error.Validation("Only knowledge concepts can be changed through this operation.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var current = ReadDocument(document.Id.Value);
        if (current is null)
            return Task.FromResult(Error.NotFound("Knowledge document", document.Id.Value.ToString("D"))
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (current.Revision != expectedRevision)
            return Task.FromResult(new ConcurrencyError(
                    $"Expected knowledge document revision {expectedRevision}, but current revision is {current.Revision}.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (document.Revision == expectedRevision)
            return Task.FromResult(ToWriteResponse(document, current.ContentHash).ToResult());
        if (document.Revision != expectedRevision + 1)
            return Task.FromResult(Error.Validation("A knowledge write must increase the revision by one.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (operation is not ("updated" or "moved"))
            return Task.FromResult(Error.Validation("The knowledge write operation is invalid.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var previousReference = current.Reference;
        var nextReference = document.Reference.ToString();
        var resolved = ReadDocument(nextReference);
        if (resolved is not null && resolved.Id != document.Id.Value)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (ReadAliasDocumentId(nextReference) is { } aliasDocumentId && aliasDocumentId != document.Id.Value)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge alias already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var importDocument = ToImportDocument(document);
        var projectedEdges = bundleReader.ProjectEdges(
            corpusOptions.BundlePath,
            importDocument,
            ReadKnownReferences());
        if (!projectedEdges.IsSuccessGetValue(out var edges))
            return Task.FromResult(projectedEdges.Error.ToFailureResult<KnowledgeDocumentWriteResponse>());
        int changedRows;
        try
        {
            changedRows = ExecuteWithResult("""
            UPDATE knowledge_documents SET
                reference = $reference,
                markdown = $markdown,
                metadata = $metadata,
                raw_frontmatter = $frontmatter,
                concept_type = $concept_type,
                lifecycle = $lifecycle,
                revision = $revision,
                updated_at = $updated_at,
                content_hash = $hash,
                embedding_state = $state
            WHERE id = $id AND revision = $expected_revision
            """,
            ("$reference", nextReference),
            ("$markdown", importDocument.Markdown),
            ("$metadata", importDocument.MetadataJson),
            ("$frontmatter", importDocument.RawFrontmatter),
            ("$concept_type", (object?)importDocument.ConceptType ?? DBNull.Value),
            ("$lifecycle", importDocument.Lifecycle),
            ("$revision", document.Revision),
            ("$updated_at", Format(document.UpdatedAt!.Value)),
            ("$hash", importDocument.ContentHash),
            ("$state", RequiresEmbedding(importDocument) ? "pending" : "not_applicable"),
            ("$id", document.Id.Value.ToString("D")),
            ("$expected_revision", expectedRevision));
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            return Task.FromResult(new ConcurrencyError(
                    $"Knowledge document revision {expectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        }
        if (changedRows != 1)
            return Task.FromResult(new ConcurrencyError(
                    $"Knowledge document revision {expectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        ArchiveEdges(previousReference, document.UpdatedAt.Value, includeIncoming: previousReference != nextReference);
        Execute("DELETE FROM knowledge_edges WHERE evidence_ref = $reference",
            ("$reference", previousReference));
        if (!string.Equals(previousReference, nextReference, StringComparison.Ordinal))
        {
            Execute("""
                INSERT INTO knowledge_aliases(old_reference, document_id, created_at)
                VALUES ($reference, $document_id, $created_at)
                ON CONFLICT(old_reference) DO NOTHING
                """,
                ("$reference", previousReference),
                ("$document_id", document.Id.Value.ToString("D")),
                ("$created_at", Format(document.UpdatedAt.Value)));
            Execute("""
                UPDATE knowledge_edges
                SET from_ref = $new_reference, evidence_ref = $new_reference,
                    evidence_revision = $revision
                WHERE evidence_ref = $old_reference
                """,
                ("$new_reference", nextReference),
                ("$revision", document.Revision),
                ("$old_reference", previousReference));
            Execute("UPDATE knowledge_edges SET to_ref = $new_reference WHERE to_ref = $old_reference",
                ("$new_reference", nextReference),
                ("$old_reference", previousReference));
            AddChange("moved", previousReference, document.Revision, "reference", document.UpdatedAt.Value);
        }
        Execute("UPDATE knowledge_edges SET resolved = 1 WHERE to_ref = $reference",
            ("$reference", nextReference));
        foreach (var edge in edges)
            InsertEdge(edge, document.UpdatedAt.Value);

        InsertRevision(
            document.Id.Value,
            importDocument,
            document.Revision,
            actor,
            document.UpdatedAt!.Value,
            operation);
        AddChange(operation, nextReference, document.Revision, "content", document.UpdatedAt.Value);
        QueueIndexingJob(document.Id.Value, document.Revision, importDocument, document.UpdatedAt.Value);
        RefreshFts(importDocument);
        return Task.FromResult(ToWriteResponse(document, importDocument.ContentHash).ToResult());
    }

    public Task<Result<KnowledgeImportStoreResult>> ImportAsync(
        KnowledgeImportBatch batch,
        KnowledgeMutationContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge imports require an active unit of work.")
                .ToFailureResult<KnowledgeImportStoreResult>());
        if (context is null || !context.IsValid)
            return Task.FromResult(Error.Validation("A knowledge import requires valid attribution and UTC time.")
                .ToFailureResult<KnowledgeImportStoreResult>());

        var validation = ValidateBatch(batch);
        if (validation is not null)
            return Task.FromResult(validation.ToFailureResult<KnowledgeImportStoreResult>());

        var imported = 0;
        var updated = 0;
        var unchanged = 0;
        var changedReferences = new HashSet<string>(StringComparer.Ordinal);
        var events = new List<Event>();
        foreach (var document in batch.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = ReadDocument(document.Reference);
            if (existing is not null
                && !string.Equals(existing.Reference, document.Reference, StringComparison.Ordinal))
            {
                unchanged++;
                continue;
            }
            if (existing is null)
            {
                var id = GuidFactory.New();
                InsertDocument(
                    id,
                    document,
                    revision: 1,
                    context.Now,
                    updatedAt: null,
                    RequiresEmbedding(document) ? "pending" : "not_applicable");
                InsertRevision(id, document, 1, context.Actor, context.Now, "imported");
                AddChange("imported", document.Reference, 1, "content", context.Now);
                QueueIndexingJob(id, 1, document, context.Now);
                events.Add(new KnowledgeDocumentImported(
                    id,
                    ImportReference(document),
                    1,
                    "imported",
                    document.ContentHash,
                    context));
                changedReferences.Add(document.Reference);
                imported++;
            }
            else if (!string.Equals(existing.ContentHash, document.ContentHash, StringComparison.Ordinal))
            {
                var revision = checked(existing.Revision + 1);
                UpdateDocument(
                    existing.Id,
                    document,
                    revision,
                    context.Now,
                    RequiresEmbedding(document) ? "pending" : "not_applicable");
                InsertRevision(existing.Id, document, revision, context.Actor, context.Now, "updated");
                AddChange("updated", document.Reference, revision, "content", context.Now);
                QueueIndexingJob(existing.Id, revision, document, context.Now);
                events.Add(new KnowledgeDocumentImported(
                    existing.Id,
                    ImportReference(document),
                    revision,
                    "updated",
                    document.ContentHash,
                    context));
                changedReferences.Add(document.Reference);
                updated++;
            }
            else
            {
                unchanged++;
            }
        }

        var affectedEdgeSources = batch.Edges
            .Where(edge => changedReferences.Contains(edge.FromReference)
                || changedReferences.Contains(edge.ToReference))
            .Select(edge => edge.FromReference)
            .Concat(changedReferences)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var reference in affectedEdgeSources)
        {
            ArchiveEdges(reference, context.Now);
            Execute("DELETE FROM knowledge_edges WHERE evidence_ref = $reference", ("$reference", reference));
        }

        var unresolved = 0;
        var relationships = 0;
        foreach (var edge in batch.Edges.Where(edge => affectedEdgeSources.Contains(edge.FromReference)))
        {
            var insertedEdge = InsertEdge(edge, context.Now);
            relationships++;
            if (!insertedEdge.IsResolved)
                unresolved++;
        }

        foreach (var document in batch.Documents.Where(document => changedReferences.Contains(document.Reference)))
            RefreshFts(document);
        foreach (var document in batch.Documents.Where(document => document.Owner == "source"))
            RefreshSourceState(document, context.Now);
        MarkMissingSourcesUnavailable(batch.Documents, context.Now);

        var snapshot = Snapshot();
        return Task.FromResult(new KnowledgeImportStoreResult(
            new KnowledgeImportResponse(
                imported, updated, unchanged, relationships, unresolved, snapshot),
            events.ToArray()).ToResult());
    }

    public Task<Result<KnowledgeDocumentReadModel>> GetAsync(
        string reference,
        int? revision = null,
        int? firstLine = null,
        int? lastLine = null,
        string? continuationToken = null,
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

        if (continuationToken is not null)
        {
            if (firstLine.HasValue
                || !TryDecodeDocumentContinuation(
                    continuationToken,
                    out var tokenDocumentId,
                    out var tokenRevision,
                    out var tokenFirstLine))
                return Task.FromResult(Error.Validation("The knowledge range continuation token is invalid.")
                    .ToFailureResult<KnowledgeDocumentReadModel>());
            if (tokenDocumentId != current.Id
                || (revision.HasValue && revision.Value != tokenRevision))
                return Task.FromResult(new ConcurrencyError("The knowledge range continuation does not match this document revision.")
                    .ToFailureResult<KnowledgeDocumentReadModel>());
            revision = tokenRevision;
            firstLine = tokenFirstLine;
        }
        if (firstLine.HasValue && lastLine.HasValue && lastLine.Value < firstLine.Value)
            return Task.FromResult(Error.Validation("Knowledge line ranges must be positive and ordered.")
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
            complete || last >= allLines.Length
                ? null
                : EncodeDocumentContinuation(snapshot.Id, snapshot.Revision, last + 1),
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

    public Task<Result<KnowledgeSearchResponse>> SearchAsync(
        SearchKnowledgeQuery query,
        float[]? queryVector = null,
        string? embeddingModel = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query.Text))
            return Task.FromResult(Error.Validation("A knowledge search query is required.")
                .ToFailureResult<KnowledgeSearchResponse>());
        if (!Enum.IsDefined(query.Mode) || query.Page is < 1 or > 10000 || query.PageSize is < 1 or > 100)
            return Task.FromResult(Error.Validation("Knowledge search mode or page values are invalid.")
                .ToFailureResult<KnowledgeSearchResponse>());
        var model = embeddingModel ?? string.Empty;
        var fingerprint = SearchFingerprint(query, model);
        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(
                    query.ContinuationToken,
                    out var tokenSnapshot,
                    out offset,
                    out var tokenFingerprint)
                || !string.Equals(tokenFingerprint, fingerprint, StringComparison.Ordinal))
                return Task.FromResult(Error.Validation("The knowledge search continuation token is invalid.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                    .ToFailureResult<KnowledgeSearchResponse>());
        }
        else if (query.Page > 1)
        {
            return Task.FromResult(Error.Validation("Later search pages require a snapshot-bound continuation token.")
                .ToFailureResult<KnowledgeSearchResponse>());
        }

        if (query.Mode is KnowledgeSearchMode.Semantic or KnowledgeSearchMode.Hybrid)
        {
            if (queryVector is null || queryVector.Length == 0
                || queryVector.Any(value => !float.IsFinite(value))
                || string.IsNullOrWhiteSpace(embeddingModel))
                return Task.FromResult(Error.Validation("Semantic search requires a valid local query embedding.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            try
            {
                _ = KnowledgeVectorSimilarity.ComputeCosineSimilarity(queryVector, queryVector);
            }
            catch (ArgumentException)
            {
                return Task.FromResult(Error.Validation("The query embedding is invalid.")
                    .ToFailureResult<KnowledgeSearchResponse>());
            }
            return Task.FromResult(SearchWithVectors(query, queryVector, model, fingerprint, snapshot, offset));
        }

        var terms = Regex.Matches(query.Text, @"[\p{L}\p{N}_]+")
            .Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (query.Mode == KnowledgeSearchMode.Keyword && terms.Length == 0)
            return Task.FromResult(Error.Validation("A keyword search requires at least one searchable term.")
                .ToFailureResult<KnowledgeSearchResponse>());

        var sourceFilter = query.Mode == KnowledgeSearchMode.Literal
            ? ""
            : "JOIN knowledge_documents_fts f ON f.document_id = d.id";
        var matchFilter = query.Mode == KnowledgeSearchMode.Literal
            ? """
              AND (instr(lower(d.reference), lower($text)) > 0
                   OR instr(lower(d.markdown), lower($text)) > 0
                   OR instr(lower(d.metadata), lower($text)) > 0)
              """
            : "AND knowledge_documents_fts MATCH $fts";
        var where = $"""
            FROM knowledge_documents d
            {sourceFilter}
            WHERE ($prefix IS NULL OR substr(d.reference, 1, length($prefix)) = $prefix)
              AND ($concept_type IS NULL OR d.concept_type = $concept_type)
              AND ($lifecycle IS NULL OR d.lifecycle = $lifecycle)
              {matchFilter}
            """;
        var ftsQuery = string.Join(" OR ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\""));
        var count = ExecuteSearchCount(where, query, ftsQuery);
        using var command = CreateCommand($"""
            SELECT d.id, d.reference, d.kind, d.markdown, d.lifecycle, d.revision, d.owner,
                   d.raw_frontmatter, d.content_hash
            {where}
            ORDER BY {(query.Mode == KnowledgeSearchMode.Keyword ? "bm25(knowledge_documents_fts), " : "")}d.reference COLLATE BINARY
            LIMIT $limit OFFSET $offset
            """);
        AddSearchParameters(command, query, ftsQuery);
        command.Parameters.AddWithValue("$limit", query.PageSize);
        command.Parameters.AddWithValue("$offset", offset);
        var candidates = new List<SearchCandidate>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                candidates.Add(new SearchCandidate(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    Enum.Parse<KnowledgeDocumentType>(reader.GetString(2), true),
                    reader.GetString(3),
                    Enum.Parse<KnowledgeLifecycle>(reader.GetString(4), true),
                    reader.GetInt32(5),
                    reader.GetString(6),
                    reader.GetString(7)));
            }
        }

        var results = candidates.Select(candidate =>
        {
            var warnings = new List<string>();
            if (candidate.Lifecycle != KnowledgeLifecycle.Stable)
                warnings.Add($"lifecycle:{candidate.Lifecycle.ToString().ToLowerInvariant()}");
            var sourceState = ReadSourceState(candidate.Id);
            if (sourceState is not null && sourceState != "current")
                warnings.Add($"source:{sourceState}");
            return new KnowledgeSearchResult(
                candidate.Reference,
                candidate.Kind,
                ReadTitle(candidate.RawFrontmatter, candidate.Reference),
                FindSnippet(candidate.Markdown, query.Text, terms),
                candidate.Revision,
                candidate.Lifecycle,
                candidate.Owner,
                null,
                query.Mode,
                ReadSources(candidate.Reference),
                IsComplete: false,
                warnings.ToArray());
        }).ToArray();

        var activeModes = new[] { query.Mode };
        var diagnostics = new KnowledgeSearchDiagnostics(
            activeModes,
            Count("SELECT COUNT(*) FROM knowledge_documents"),
            Count("SELECT COUNT(*) FROM knowledge_documents_fts"),
            Count("""
                SELECT COUNT(*) FROM knowledge_embeddings e
                JOIN knowledge_documents d ON d.id = e.document_id AND d.revision = e.revision
                WHERE ($model IS NULL OR e.model = $model) AND e.content_hash = d.content_hash
                """, ("$model", (object?)embeddingModel ?? DBNull.Value)),
            ReadSearchWarnings());
        var totalPages = count == 0 ? 0 : (count + query.PageSize - 1) / query.PageSize;
        if (Snapshot() != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                    .ToFailureResult<KnowledgeSearchResponse>());
        var next = offset + results.Length < count
                ? EncodeFingerprintContinuation(snapshot, offset + results.Length, fingerprint)
                : null;
        var response = new KnowledgeSearchResponse(
                results, offset / query.PageSize + 1, query.PageSize, count, totalPages, snapshot, diagnostics, next);
        return Task.FromResult(response.ToResult());
    }

    private Result<KnowledgeSearchResponse> SearchWithVectors(
        SearchKnowledgeQuery query,
        float[] queryVector,
        string embeddingModel,
        string fingerprint,
        long snapshot,
        int offset)
    {
        var terms = Regex.Matches(query.Text, @"[\p{L}\p{N}_]+")
            .Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (query.Mode == KnowledgeSearchMode.Hybrid && terms.Length == 0)
            terms = [];

        using var candidateCommand = CreateCommand("""
            SELECT d.id, d.reference, d.kind, d.markdown, d.lifecycle, d.revision, d.owner,
                   d.raw_frontmatter, e.vector, e.dimensions
            FROM knowledge_documents d
            LEFT JOIN knowledge_embeddings e
              ON e.document_id = d.id AND e.revision = d.revision
             AND e.content_hash = d.content_hash AND e.model = $model
            WHERE ($prefix IS NULL OR substr(d.reference, 1, length($prefix)) = $prefix)
              AND ($concept_type IS NULL OR d.concept_type = $concept_type)
              AND ($lifecycle IS NULL OR d.lifecycle = $lifecycle)
            """);
        AddSearchScopeParameters(candidateCommand, query);
        candidateCommand.Parameters.AddWithValue("$model", embeddingModel);
        var candidates = new Dictionary<Guid, VectorCandidate>();
        var semanticRanks = new Dictionary<Guid, (int Rank, double Similarity)>();
        var dimensionMismatches = 0;
        using (var reader = candidateCommand.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = Guid.Parse(reader.GetString(0));
                var candidate = new VectorCandidate(
                    id,
                    reader.GetString(1),
                    Enum.Parse<KnowledgeDocumentType>(reader.GetString(2), true),
                    reader.GetString(3),
                    Enum.Parse<KnowledgeLifecycle>(reader.GetString(4), true),
                    reader.GetInt32(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.IsDBNull(8) ? null : (byte[])reader[8],
                    reader.IsDBNull(9) ? null : reader.GetInt32(9));
                candidates.Add(id, candidate);
                if (candidate.Vector is null)
                    continue;
                if (candidate.Dimensions != queryVector.Length
                    || candidate.Vector.Length != queryVector.Length * sizeof(float))
                {
                    dimensionMismatches++;
                    continue;
                }
                var vector = new float[candidate.Dimensions!.Value];
                Buffer.BlockCopy(candidate.Vector, 0, vector, 0, candidate.Vector.Length);
                semanticRanks[id] = (0, KnowledgeVectorSimilarity.ComputeCosineSimilarity(queryVector, vector));
            }
        }

        var orderedSemantic = semanticRanks
            .OrderByDescending(item => item.Value.Similarity)
            .ThenBy(item => candidates[item.Key].Reference, StringComparer.Ordinal)
            .Select((item, index) => (item.Key, item.Value.Similarity, Rank: index + 1))
            .ToArray();
        semanticRanks = orderedSemantic.ToDictionary(
            item => item.Key,
            item => (item.Rank, item.Similarity));

        var keywordRanks = new Dictionary<Guid, int>();
        if (query.Mode == KnowledgeSearchMode.Hybrid && terms.Length > 0)
        {
            var ftsQuery = string.Join(" OR ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\""));
            using var keywordCommand = CreateCommand("""
                SELECT d.id
                FROM knowledge_documents_fts
                JOIN knowledge_documents d ON d.id = knowledge_documents_fts.document_id
                WHERE knowledge_documents_fts MATCH $fts
                  AND ($prefix IS NULL OR substr(d.reference, 1, length($prefix)) = $prefix)
                  AND ($concept_type IS NULL OR d.concept_type = $concept_type)
                  AND ($lifecycle IS NULL OR d.lifecycle = $lifecycle)
                ORDER BY bm25(knowledge_documents_fts), d.reference COLLATE BINARY
                """);
            keywordCommand.Parameters.AddWithValue("$fts", ftsQuery);
            AddSearchScopeParameters(keywordCommand, query);
            using var reader = keywordCommand.ExecuteReader();
            var rank = 0;
            while (reader.Read())
            {
                var id = Guid.Parse(reader.GetString(0));
                if (candidates.ContainsKey(id))
                    keywordRanks[id] = ++rank;
            }
        }

        var ranked = candidates.Keys
            .Where(id => semanticRanks.ContainsKey(id)
                || (query.Mode == KnowledgeSearchMode.Hybrid && keywordRanks.ContainsKey(id)))
            .Select(id =>
            {
                var semantic = semanticRanks.GetValueOrDefault(id);
                var keywordRank = keywordRanks.GetValueOrDefault(id);
                var score = query.Mode == KnowledgeSearchMode.Semantic
                    ? semantic.Similarity
                    : (semantic.Rank == 0 ? 0 : 1d / (60 + semantic.Rank))
                      + (keywordRank == 0 ? 0 : 1d / (60 + keywordRank));
                return (Candidate: candidates[id], Score: score, SemanticRank: semantic.Rank, KeywordRank: keywordRank);
            })
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Candidate.Reference, StringComparer.Ordinal)
            .ToArray();
        var count = ranked.Length;
        var results = ranked.Skip(offset).Take(query.PageSize).Select(item =>
        {
            var candidate = item.Candidate;
            var warnings = new List<string>();
            if (candidate.Lifecycle != KnowledgeLifecycle.Stable)
                warnings.Add($"lifecycle:{candidate.Lifecycle.ToString().ToLowerInvariant()}");
            var sourceState = ReadSourceState(candidate.Id);
            if (sourceState is not null && sourceState != "current")
                warnings.Add($"source:{sourceState}");
            return new KnowledgeSearchResult(
                candidate.Reference,
                candidate.Kind,
                ReadTitle(candidate.RawFrontmatter, candidate.Reference),
                FindSnippet(candidate.Markdown, query.Text, terms),
                candidate.Revision,
                candidate.Lifecycle,
                candidate.Owner,
                item.Score,
                query.Mode,
                ReadSources(candidate.Reference),
                IsComplete: false,
                warnings.ToArray());
        }).ToArray();

        var diagnosticsWarnings = ReadSearchWarnings().ToList();
        if (dimensionMismatches > 0)
            diagnosticsWarnings.Add($"embedding_dimension_mismatch:{dimensionMismatches}");
        var embeddableCandidates = candidates.Values.Count(candidate =>
            candidate.Owner == "source" || candidate.Kind == KnowledgeDocumentType.Concept);
        var indexedCandidates = semanticRanks.Count;
        if (embeddableCandidates > indexedCandidates)
            diagnosticsWarnings.Add($"embedding_coverage:{indexedCandidates}/{embeddableCandidates}");
        var diagnostics = new KnowledgeSearchDiagnostics(
            query.Mode == KnowledgeSearchMode.Hybrid
                ? [KnowledgeSearchMode.Keyword, KnowledgeSearchMode.Semantic]
                : [KnowledgeSearchMode.Semantic],
            Count("SELECT COUNT(*) FROM knowledge_documents"),
            Count("SELECT COUNT(*) FROM knowledge_documents_fts"),
            Count("""
                SELECT COUNT(*) FROM knowledge_embeddings e
                JOIN knowledge_documents d ON d.id = e.document_id AND d.revision = e.revision
                WHERE e.model = $model AND e.content_hash = d.content_hash
                """, ("$model", embeddingModel)),
            diagnosticsWarnings.ToArray());
        if (Snapshot() != snapshot)
            return new ConcurrencyError("The knowledge corpus changed during search enumeration.")
                .ToFailureResult<KnowledgeSearchResponse>();
        var totalPages = count == 0 ? 0 : (count + query.PageSize - 1) / query.PageSize;
        var next = offset + results.Length < count
            ? EncodeFingerprintContinuation(snapshot, offset + results.Length, fingerprint)
            : null;
        return new KnowledgeSearchResponse(
            results, offset / query.PageSize + 1, query.PageSize, count, totalPages, snapshot, diagnostics, next).ToResult();
    }

    public Task<Result<KnowledgeRelationshipPage>> GetRelationshipsAsync(
        GetKnowledgeRelationshipsQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference)
            || !Enum.IsDefined(query.Direction)
            || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge relationship query values are invalid.")
                .ToFailureResult<KnowledgeRelationshipPage>());

        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeContinuation(query.ContinuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The knowledge relationship continuation token is invalid.")
                    .ToFailureResult<KnowledgeRelationshipPage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship enumeration.")
                    .ToFailureResult<KnowledgeRelationshipPage>());
        }

        using var command = CreateCommand("""
            SELECT id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                   evidence_location, context, anchor, original_target, resolved
            FROM knowledge_edges
            WHERE (
                ($direction = 'Outgoing' AND from_ref = $reference)
                OR ($direction = 'Incoming' AND to_ref = $reference)
                OR ($direction = 'Both' AND (from_ref = $reference OR to_ref = $reference))
            )
            AND ($relation IS NULL OR relation = $relation)
            ORDER BY from_ref COLLATE BINARY, to_ref COLLATE BINARY, id COLLATE BINARY
            LIMIT $limit OFFSET $offset
            """);
        command.Parameters.AddWithValue("$reference", query.Reference);
        command.Parameters.AddWithValue("$direction", query.Direction.ToString());
        command.Parameters.AddWithValue("$relation", (object?)query.Relation ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", query.PageSize + 1);
        command.Parameters.AddWithValue("$offset", offset);
        var items = new List<KnowledgeRelationshipReadModel>();
        var hasMore = false;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (items.Count == query.PageSize)
                {
                    hasMore = true;
                    break;
                }
                items.Add(new KnowledgeRelationshipReadModel(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.GetInt32(11) == 1));
            }
        }
        return Task.FromResult(new KnowledgeRelationshipPage(
            items.ToArray(),
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Count) : null).ToResult());
    }

    public Task<Result<KnowledgeRelationshipHistoryPage>> GetRelationshipHistoryAsync(
        GetKnowledgeRelationshipHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference)
            || !Enum.IsDefined(query.Direction)
            || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge relationship history query values are invalid.")
                .ToFailureResult<KnowledgeRelationshipHistoryPage>());

        var snapshot = Snapshot();
        var fingerprint = RelationshipHistoryFingerprint(query);
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(
                    query.ContinuationToken,
                    out var tokenSnapshot,
                    out offset,
                    out var tokenFingerprint))
                return Task.FromResult(Error.Validation("The knowledge relationship history continuation token is invalid.")
                    .ToFailureResult<KnowledgeRelationshipHistoryPage>());
            if (tokenSnapshot != snapshot
                || !string.Equals(tokenFingerprint, fingerprint, StringComparison.Ordinal))
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship history enumeration.")
                    .ToFailureResult<KnowledgeRelationshipHistoryPage>());
        }

        using var command = CreateCommand("""
            SELECT edge_id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                   evidence_location, context, anchor, original_target, resolved, archived_at
            FROM knowledge_edge_history
            WHERE (
                ($direction = 'Outgoing' AND from_ref = $reference)
                OR ($direction = 'Incoming' AND to_ref = $reference)
                OR ($direction = 'Both' AND (from_ref = $reference OR to_ref = $reference))
            )
            AND ($relation IS NULL OR relation = $relation)
            ORDER BY history_id DESC
            LIMIT $limit OFFSET $offset
            """);
        command.Parameters.AddWithValue("$reference", query.Reference);
        command.Parameters.AddWithValue("$direction", query.Direction.ToString());
        command.Parameters.AddWithValue("$relation", (object?)query.Relation ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", query.PageSize + 1);
        command.Parameters.AddWithValue("$offset", offset);

        var items = new List<KnowledgeRelationshipHistoryReadModel>();
        var hasMore = false;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (items.Count == query.PageSize)
                {
                    hasMore = true;
                    break;
                }
                items.Add(new KnowledgeRelationshipHistoryReadModel(
                    new KnowledgeRelationshipReadModel(
                        Guid.Parse(reader.GetString(0)),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4),
                        reader.GetString(5),
                        reader.GetInt32(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7),
                        reader.GetString(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9),
                        reader.IsDBNull(10) ? null : reader.GetString(10),
                        reader.GetInt32(11) == 1),
                    DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture)));
            }
        }
        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship history enumeration.")
                .ToFailureResult<KnowledgeRelationshipHistoryPage>());

        return Task.FromResult(new KnowledgeRelationshipHistoryPage(
            items.ToArray(),
            snapshot,
            !hasMore,
            hasMore ? EncodeFingerprintContinuation(snapshot, offset + items.Count, fingerprint) : null).ToResult());
    }

    public Task<Result<KnowledgeSourceImpactResponse>> GetSourceImpactAsync(
        GetKnowledgeSourceImpactQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.SourceReference)
            || !query.SourceReference.StartsWith("source:", StringComparison.Ordinal)
            || query.MaxDepth is < 0 or > 8)
            return Task.FromResult(Error.Validation("Knowledge source-impact query values are invalid.")
                .ToFailureResult<KnowledgeSourceImpactResponse>());

        const int maxResults = 500;
        var snapshot = Snapshot();
        var complete = true;
        var directEvidence = ReadEdgesToTarget(query.SourceReference, "derived_from", maxResults + 1);
        if (directEvidence.Count > maxResults)
        {
            directEvidence.RemoveRange(maxResults, directEvidence.Count - maxResults);
            complete = false;
        }
        directEvidence.RemoveAll(edge => !edge.FromReference.StartsWith("concept:", StringComparison.Ordinal));

        var visited = directEvidence.Select(edge => edge.FromReference).ToHashSet(StringComparer.Ordinal);
        var frontier = directEvidence
            .GroupBy(edge => edge.FromReference, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new[] { group.First() }, StringComparer.Ordinal);
        var candidates = new List<KnowledgeSourceImpactCandidate>();
        for (var depth = 1; depth <= query.MaxDepth && frontier.Count > 0 && complete; depth++)
        {
            var nextFrontier = new Dictionary<string, KnowledgeRelationshipReadModel[]>(StringComparer.Ordinal);
            foreach (var (affectedReference, sourcePath) in frontier.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var incomingEdges = ReadEdgesToTarget(affectedReference, relation: null, maxResults + 1);
                if (incomingEdges.Count > maxResults)
                {
                    incomingEdges.RemoveRange(maxResults, incomingEdges.Count - maxResults);
                    complete = false;
                }
                foreach (var edge in incomingEdges)
                {
                    if (!edge.IsResolved
                        || !edge.FromReference.StartsWith("concept:", StringComparison.Ordinal)
                        || !visited.Add(edge.FromReference))
                        continue;

                    var evidencePath = new[] { edge }.Concat(sourcePath).ToArray();
                    candidates.Add(new KnowledgeSourceImpactCandidate(edge.FromReference, depth, evidencePath));
                    nextFrontier.Add(edge.FromReference, evidencePath);
                    if (candidates.Count == maxResults)
                    {
                        complete = false;
                        break;
                    }
                }
                if (!complete)
                    break;
            }
            frontier = nextFrontier;
        }

        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during source-impact enumeration.")
                .ToFailureResult<KnowledgeSourceImpactResponse>());
        return Task.FromResult(new KnowledgeSourceImpactResponse(
            query.SourceReference,
            directEvidence.ToArray(),
            candidates.ToArray(),
            query.MaxDepth,
            snapshot,
            complete).ToResult());
    }

    public Task<Result<KnowledgeRevisionPage>> GetHistoryAsync(
        string reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(reference))
            return Task.FromResult(Error.Validation("A namespaced knowledge reference is required.")
                .ToFailureResult<KnowledgeRevisionPage>());
        var document = ReadDocument(reference);
        if (document is null)
            return Task.FromResult(Error.NotFound("Knowledge document", reference)
                .ToFailureResult<KnowledgeRevisionPage>());

        var documentId = document.Id.ToString("D");
        var revisionAttributions = transaction.Context.AuditEntries.AsNoTracking()
            .Where(entry => entry.AggregateType == "KnowledgeDocument" && entry.AggregateId == documentId)
            .OrderBy(entry => entry.Sequence)
            .Select(entry => new { entry.AggregateVersion, entry.Attribution })
            .ToArray()
            .GroupBy(entry => entry.AggregateVersion)
            .ToDictionary(group => group.Key, group => group.Last().Attribution);

        using var command = CreateCommand("""
            SELECT revision, reference, content_hash, actor, changed_at, operation
            FROM knowledge_revisions
            WHERE document_id = $id
            ORDER BY revision DESC
            """);
        command.Parameters.AddWithValue("$id", documentId);
        using var reader = command.ExecuteReader();
        var revisions = new List<KnowledgeRevisionReadModel>();
        while (reader.Read())
        {
            revisions.Add(new KnowledgeRevisionReadModel(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                reader.GetString(5),
                ReadRevisionAttribution(revisionAttributions.GetValueOrDefault(reader.GetInt32(0)))));
        }
        return Task.FromResult(new KnowledgeRevisionPage(revisions.ToArray()).ToResult());
    }

    private static Cylon.Application.Contracts.CallerAttribution ReadRevisionAttribution(string? payload)
    {
        var storedAttribution = payload is null
            ? null
            : JsonSerializer.Deserialize<Cylon.Application.Contracts.CallerAttribution>(payload);
        if (storedAttribution is null)
            return ContractMappings.ToContract(CallerAttribution.UnknownLegacy());

        var attribution = ContractMappings.ToDomain(storedAttribution);
        if (!attribution.IsSuccessGetValue(out var domainAttribution))
            throw new InvalidOperationException("The stored knowledge revision attribution is invalid.");

        return ContractMappings.ToContract(domainAttribution);
    }

    public Task<Result<KnowledgePathResponse>> GetPathAsync(
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.FromReference)
            || !IsValidReference(query.ToReference)
            || !Enum.IsDefined(query.Direction)
            || query.MaxDepth is < 1 or > 8)
            return Task.FromResult(Error.Validation("Knowledge path query values are invalid.")
                .ToFailureResult<KnowledgePathResponse>());

        var edges = new List<KnowledgeRelationshipReadModel>();
        using (var command = CreateCommand("""
            SELECT id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                   evidence_location, context, anchor, original_target, resolved
            FROM knowledge_edges
            WHERE $relation IS NULL OR relation = $relation
            ORDER BY from_ref COLLATE BINARY, to_ref COLLATE BINARY, id COLLATE BINARY
            """))
        {
            command.Parameters.AddWithValue("$relation", (object?)query.Relation ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                edges.Add(new KnowledgeRelationshipReadModel(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.GetInt32(11) == 1));
            }
        }

        var visited = new HashSet<string>(StringComparer.Ordinal) { query.FromReference };
        var parents = new Dictionary<string, (string Previous, KnowledgeRelationshipReadModel Edge)>(
            StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal) { [query.FromReference] = 0 };
        var queue = new Queue<string>();
        queue.Enqueue(query.FromReference);
        var found = string.Equals(query.FromReference, query.ToReference, StringComparison.Ordinal);
        var reachedDepthLimit = false;
        while (queue.Count > 0 && !found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            var depth = depths[current];
            var neighbors = edges.Select(edge => (Edge: edge, Reference: Neighbor(edge, current, query.Direction)))
                .Where(item => item.Reference is not null)
                .OrderBy(item => item.Reference, StringComparer.Ordinal)
                .ThenBy(item => item.Edge.Id)
                .ToArray();
            if (depth >= query.MaxDepth)
            {
                if (neighbors.Any(item => !visited.Contains(item.Reference!)))
                    reachedDepthLimit = true;
                continue;
            }

            foreach (var (edge, reference) in neighbors)
            {
                var next = reference!;
                if (!visited.Add(next))
                    continue;
                parents[next] = (current, edge);
                depths[next] = depth + 1;
                if (string.Equals(next, query.ToReference, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
                queue.Enqueue(next);
            }
        }

        var pathReferences = new List<string>();
        var pathEdges = new List<KnowledgeRelationshipReadModel>();
        if (found)
        {
            var current = query.ToReference;
            pathReferences.Add(current);
            while (!string.Equals(current, query.FromReference, StringComparison.Ordinal))
            {
                var parent = parents[current];
                pathEdges.Add(parent.Edge);
                current = parent.Previous;
                pathReferences.Add(current);
            }
            pathReferences.Reverse();
            pathEdges.Reverse();
        }
        else
        {
            pathReferences.Add(query.FromReference);
        }

        return Task.FromResult(new KnowledgePathResponse(
            pathReferences.ToArray(),
            pathEdges.ToArray(),
            query.MaxDepth,
            Snapshot(),
            found || !reachedDepthLimit).ToResult());
    }

    public Task<Result<KnowledgeSharedSourcePage>> GetSharedSourcesAsync(
        GetKnowledgeSharedSourcesQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidReference(query.Reference) || query.PageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge shared-source query values are invalid.")
                .ToFailureResult<KnowledgeSharedSourcePage>());

        var snapshot = Snapshot();
        var offset = 0;
        if (query.ContinuationToken is not null)
        {
            if (!TryDecodeContinuation(query.ContinuationToken, out var tokenSnapshot, out offset))
                return Task.FromResult(Error.Validation("The shared-source continuation token is invalid.")
                    .ToFailureResult<KnowledgeSharedSourcePage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during shared-source enumeration.")
                    .ToFailureResult<KnowledgeSharedSourcePage>());
        }

        using var command = CreateCommand("""
            SELECT DISTINCT source.to_ref, related.from_ref, related.evidence_ref,
                   related.evidence_revision, related.context
            FROM knowledge_edges source
            JOIN knowledge_edges related ON related.to_ref = source.to_ref
            WHERE source.from_ref = $reference
              AND source.relation = 'derived_from'
              AND related.relation = 'derived_from'
              AND related.from_ref <> source.from_ref
            ORDER BY source.to_ref COLLATE BINARY, related.from_ref COLLATE BINARY,
                     related.evidence_ref COLLATE BINARY
            LIMIT $limit OFFSET $offset
            """);
        command.Parameters.AddWithValue("$reference", query.Reference);
        command.Parameters.AddWithValue("$limit", query.PageSize + 1);
        command.Parameters.AddWithValue("$offset", offset);
        var items = new List<KnowledgeSharedSourceReadModel>();
        var hasMore = false;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (items.Count == query.PageSize)
                {
                    hasMore = true;
                    break;
                }
                items.Add(new KnowledgeSharedSourceReadModel(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetString(4)));
            }
        }
        return Task.FromResult(new KnowledgeSharedSourcePage(
            items.ToArray(),
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Count) : null).ToResult());
    }

    public Task<Result<KnowledgeIndexingJob?>> ClaimNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot be claimed inside a knowledge write.")
                .ToFailureResult<KnowledgeIndexingJob?>());

        var connection = (SqliteConnection)transaction.Context.Database.GetDbConnection();
        Guid? jobId = null;
        Guid documentId = default;
        int revision = 0;
        int attempt = 0;
        string? hash = null;
        using (var databaseTransaction = connection.BeginTransaction(deferred: false))
        {
            var claimTime = Format(DateTimeOffset.UtcNow);
            using (var expire = connection.CreateCommand())
            {
                expire.Transaction = databaseTransaction;
                expire.CommandText = """
                    UPDATE knowledge_indexing_jobs
                    SET state = 'failed', error = 'Indexing retry limit reached after host interruption.',
                        completed_at = $completed_at
                    WHERE state = 'processing' AND attempts >= 3
                      AND julianday(started_at) < julianday('now', '-5 minutes')
                    """;
                expire.Parameters.AddWithValue("$completed_at", claimTime);
                expire.ExecuteNonQuery();
            }
            using (var failDocuments = connection.CreateCommand())
            {
                failDocuments.Transaction = databaseTransaction;
                failDocuments.CommandText = """
                    UPDATE knowledge_documents SET embedding_state = 'failed'
                    WHERE EXISTS (
                        SELECT 1 FROM knowledge_indexing_jobs j
                        WHERE j.document_id = knowledge_documents.id
                          AND j.revision = knowledge_documents.revision
                          AND j.content_hash = knowledge_documents.content_hash
                          AND j.state = 'failed'
                          AND j.error = 'Indexing retry limit reached after host interruption.'
                          AND j.completed_at = $completed_at
                    )
                    """;
                failDocuments.Parameters.AddWithValue("$completed_at", claimTime);
                failDocuments.ExecuteNonQuery();
            }
            using (var history = connection.CreateCommand())
            {
                history.Transaction = databaseTransaction;
                history.CommandText = """
                    INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
                    SELECT 'index_failed', d.reference, d.revision, 'indexing', $completed_at
                    FROM knowledge_documents d
                    JOIN knowledge_indexing_jobs j ON j.document_id = d.id AND j.revision = d.revision
                    WHERE j.state = 'failed'
                      AND j.error = 'Indexing retry limit reached after host interruption.'
                      AND j.completed_at = $completed_at
                    """;
                history.Parameters.AddWithValue("$completed_at", claimTime);
                history.ExecuteNonQuery();
            }
            using var command = connection.CreateCommand();
            command.Transaction = databaseTransaction;
            command.CommandText = """
                UPDATE knowledge_indexing_jobs
                SET state = 'processing', attempts = attempts + 1, error = NULL, started_at = $started_at
                WHERE id = (
                    SELECT id FROM knowledge_indexing_jobs
                    WHERE (state = 'pending' AND attempts < 3)
                       OR (state = 'processing' AND attempts < 3
                           AND julianday(started_at) < julianday('now', '-5 minutes'))
                    ORDER BY requested_at, id
                    LIMIT 1
                )
                RETURNING id, document_id, revision, attempts, content_hash
                """;
            command.Parameters.AddWithValue("$started_at", Format(DateTimeOffset.UtcNow));
            using (var reader = command.ExecuteReader())
            {
                if (reader.Read())
                {
                    jobId = Guid.Parse(reader.GetString(0));
                    documentId = Guid.Parse(reader.GetString(1));
                    revision = reader.GetInt32(2);
                    attempt = reader.GetInt32(3);
                    hash = reader.GetString(4);
                }
            }
            databaseTransaction.Commit();
        }

        if (!jobId.HasValue)
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));

        using var markdownCommand = CreateCommand("""
            SELECT raw_frontmatter || char(10) || markdown FROM knowledge_documents
            WHERE id = $id AND revision = $revision AND content_hash = $hash
            """);
        markdownCommand.Parameters.AddWithValue("$id", documentId.ToString("D"));
        markdownCommand.Parameters.AddWithValue("$revision", revision);
        markdownCommand.Parameters.AddWithValue("$hash", hash!);
        var markdown = markdownCommand.ExecuteScalar() as string;
        if (markdown is null)
        {
            Execute("UPDATE knowledge_indexing_jobs SET state = 'stale', completed_at = $at WHERE id = $id",
                ("$at", Format(DateTimeOffset.UtcNow)),
                ("$id", jobId.Value.ToString("D")));
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        Execute("""
            UPDATE knowledge_documents SET embedding_state = 'processing'
            WHERE id = $id AND revision = $revision AND content_hash = $hash
            """,
            ("$id", documentId.ToString("D")),
            ("$revision", revision),
            ("$hash", hash!));
        return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(new KnowledgeIndexingJob(
            jobId.Value, documentId, revision, attempt, hash!, markdown)));
    }

    public Task<Result<Unit>> PublishAsync(
        KnowledgeIndexingJob job,
        string model,
        float[] vector,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (job is null || string.IsNullOrWhiteSpace(model) || vector.Length == 0
            || vector.Any(value => !float.IsFinite(value)))
            return Task.FromResult(Error.Validation("A valid knowledge vector publication is required.")
                .ToFailureResult<Unit>());
        try
        {
            _ = KnowledgeVectorSimilarity.ComputeCosineSimilarity(vector, vector);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(Error.Validation("A knowledge vector must have nonzero magnitude.")
                .ToFailureResult<Unit>());
        }
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot be published inside a knowledge write.")
                .ToFailureResult<Unit>());

        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        var connection = (SqliteConnection)transaction.Context.Database.GetDbConnection();
        using var databaseTransaction = connection.BeginTransaction(deferred: false);
        using var insert = connection.CreateCommand();
        insert.Transaction = databaseTransaction;
        insert.CommandText = """
            INSERT INTO knowledge_embeddings(
                document_id, revision, model, dimensions, vector, content_hash, created_at
            )
            SELECT d.id, d.revision, $model, $dimensions, $vector, d.content_hash, $created_at
            FROM knowledge_documents d
            WHERE d.id = $document_id AND d.revision = $revision AND d.content_hash = $hash
              AND EXISTS (
                  SELECT 1 FROM knowledge_indexing_jobs
                  WHERE id = $job_id AND state = 'processing' AND attempts = $attempt
              )
            ON CONFLICT(document_id, revision, model) DO UPDATE SET
                dimensions = excluded.dimensions,
                vector = excluded.vector,
                content_hash = excluded.content_hash,
                created_at = excluded.created_at
            """;
        insert.Parameters.AddWithValue("$model", model);
        insert.Parameters.AddWithValue("$dimensions", vector.Length);
        insert.Parameters.AddWithValue("$vector", bytes);
        insert.Parameters.AddWithValue("$created_at", Format(DateTimeOffset.UtcNow));
        insert.Parameters.AddWithValue("$document_id", job.DocumentId.ToString("D"));
        insert.Parameters.AddWithValue("$revision", job.Revision);
        insert.Parameters.AddWithValue("$hash", job.ContentHash);
        insert.Parameters.AddWithValue("$job_id", job.Id.ToString("D"));
        insert.Parameters.AddWithValue("$attempt", job.Attempt);
        if (insert.ExecuteNonQuery() != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }

        using var update = connection.CreateCommand();
        update.Transaction = databaseTransaction;
        update.CommandText = """
            UPDATE knowledge_documents SET embedding_state = 'ready'
            WHERE id = $document_id AND revision = $revision AND content_hash = $hash
              AND EXISTS (
                  SELECT 1 FROM knowledge_indexing_jobs
                  WHERE id = $job_id AND state = 'processing' AND attempts = $attempt
              )
            """;
        update.Parameters.AddWithValue("$document_id", job.DocumentId.ToString("D"));
        update.Parameters.AddWithValue("$revision", job.Revision);
        update.Parameters.AddWithValue("$hash", job.ContentHash);
        update.Parameters.AddWithValue("$job_id", job.Id.ToString("D"));
        update.Parameters.AddWithValue("$attempt", job.Attempt);
        var current = update.ExecuteNonQuery() == 1;
        if (!current)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge document changed during indexing.")
                .ToFailureResult<Unit>());
        }
        using var finish = connection.CreateCommand();
        finish.Transaction = databaseTransaction;
        finish.CommandText = """
            UPDATE knowledge_indexing_jobs SET state = $state, completed_at = $at
            WHERE id = $id AND state = 'processing' AND attempts = $attempt
            """;
        finish.Parameters.AddWithValue("$state", "completed");
        finish.Parameters.AddWithValue("$at", Format(DateTimeOffset.UtcNow));
        finish.Parameters.AddWithValue("$id", job.Id.ToString("D"));
        finish.Parameters.AddWithValue("$attempt", job.Attempt);
        if (finish.ExecuteNonQuery() != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }
        SetCorpusMeta(connection, databaseTransaction, "embedding_model", model);
        SetCorpusMeta(connection, databaseTransaction, "embedding_dimensions", vector.Length.ToString(CultureInfo.InvariantCulture));
        using var change = connection.CreateCommand();
        change.Transaction = databaseTransaction;
        change.CommandText = """
            INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
            SELECT 'indexed', reference, revision, 'indexing', $at
            FROM knowledge_documents WHERE id = $id
            """;
        change.Parameters.AddWithValue("$at", Format(DateTimeOffset.UtcNow));
        change.Parameters.AddWithValue("$id", job.DocumentId.ToString("D"));
        change.ExecuteNonQuery();
        databaseTransaction.Commit();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    public Task<Result<Unit>> FailAsync(
        KnowledgeIndexingJob job,
        string error,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (job is null)
            return Task.FromResult(Error.Validation("A knowledge indexing job is required.")
                .ToFailureResult<Unit>());
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot fail inside a knowledge write.")
                .ToFailureResult<Unit>());
        var connection = (SqliteConnection)transaction.Context.Database.GetDbConnection();
        using var databaseTransaction = connection.BeginTransaction(deferred: false);
        var at = Format(DateTimeOffset.UtcNow);
        using var failJob = connection.CreateCommand();
        failJob.Transaction = databaseTransaction;
        failJob.CommandText = """
            UPDATE knowledge_indexing_jobs
            SET state = CASE WHEN attempts >= 3 THEN 'failed' ELSE 'pending' END,
                error = $error, completed_at = $at
            WHERE id = $id AND state = 'processing' AND attempts = $attempt
            """;
        failJob.Parameters.AddWithValue("$error", string.IsNullOrWhiteSpace(error) ? "Embedding failed." : error);
        failJob.Parameters.AddWithValue("$at", at);
        failJob.Parameters.AddWithValue("$id", job.Id.ToString("D"));
        failJob.Parameters.AddWithValue("$attempt", job.Attempt);
        if (failJob.ExecuteNonQuery() != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }
        using var updateDocument = connection.CreateCommand();
        updateDocument.Transaction = databaseTransaction;
        updateDocument.CommandText = """
            UPDATE knowledge_documents SET embedding_state = $state
            WHERE id = $id AND revision = $revision AND content_hash = $hash
            """;
        updateDocument.Parameters.AddWithValue("$state", job.Attempt >= 3 ? "failed" : "pending");
        updateDocument.Parameters.AddWithValue("$id", job.DocumentId.ToString("D"));
        updateDocument.Parameters.AddWithValue("$revision", job.Revision);
        updateDocument.Parameters.AddWithValue("$hash", job.ContentHash);
        if (updateDocument.ExecuteNonQuery() == 1)
        {
            using var change = connection.CreateCommand();
            change.Transaction = databaseTransaction;
            change.CommandText = """
                INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
                SELECT $operation, reference, revision, 'indexing', $at
                FROM knowledge_documents WHERE id = $id
                """;
            change.Parameters.AddWithValue("$operation", job.Attempt >= 3 ? "index_failed" : "index_retry");
            change.Parameters.AddWithValue("$at", at);
            change.Parameters.AddWithValue("$id", job.DocumentId.ToString("D"));
            change.ExecuteNonQuery();
        }
        databaseTransaction.Commit();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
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
                || (document.Owner == "source") != (kind == KnowledgeDocumentKind.Source)
                || (document.Owner == "source" && string.IsNullOrWhiteSpace(document.SourcePath))
                || !IsValidJson(document.MetadataJson))
                return Error.Validation("A knowledge import document contains invalid metadata or identity.");
            if (document.Owner == "source")
                continue;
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
                $revision, $created_at, $updated_at, $hash, $owner, $state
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
            ("$owner", document.Owner),
            ("$state", indexingState));

    private static Error? ValidateMutation(KnowledgeDocument document, string actor)
    {
        if (document is null || string.IsNullOrWhiteSpace(actor))
            return Error.Validation("A knowledge write requires a document and actor.");
        if (document.CreatedAt == default || document.CreatedAt.Offset != TimeSpan.Zero
            || (document.UpdatedAt.HasValue
                && (document.UpdatedAt.Value == default || document.UpdatedAt.Value.Offset != TimeSpan.Zero)))
            return Error.Validation("A knowledge write requires a UTC timestamp.");
        return null;
    }

    private static KnowledgeImportDocument ToImportDocument(KnowledgeDocument document)
    {
        var metadata = document.Metadata.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var frontmatter = metadata.TryGetValue("rawFrontmatter", out var rawFrontmatterValue)
            && rawFrontmatterValue.ValueKind == JsonValueKind.String
                ? rawFrontmatterValue.GetString()!
                : CreateFrontmatter(metadata, document);
        var metadataJson = JsonSerializer.Serialize(metadata);
        var contentHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(document.Markdown))).ToLowerInvariant();
        return new KnowledgeImportDocument(
            document.Reference.ToString(),
            document.Kind.ToString(),
            document.Markdown,
            metadataJson,
            frontmatter,
            document.ConceptType,
            document.Lifecycle.ToString(),
            contentHash,
            MetadataText(metadata, "title") ?? ReadTitle(frontmatter, document.Reference.ToString()),
            MetadataText(metadata, "description") ?? ReadFrontmatterScalar(frontmatter, "description") ?? string.Empty,
            MetadataText(metadata, "tags") ?? ReadFrontmatterScalar(frontmatter, "tags") ?? string.Empty);
    }

    private static KnowledgeReference ImportReference(KnowledgeImportDocument document)
    {
        var kind = Enum.Parse<KnowledgeDocumentKind>(document.Kind, ignoreCase: true);
        var value = document.Reference[(document.Reference.IndexOf(':') + 1)..];
        var reference = kind switch
        {
            KnowledgeDocumentKind.Concept => KnowledgeReference.Concept(value),
            KnowledgeDocumentKind.Index => KnowledgeReference.Index(value),
            KnowledgeDocumentKind.Log => KnowledgeReference.Log(value),
            KnowledgeDocumentKind.Source => KnowledgeReference.RepositorySource(value),
            _ => Error.Validation("The imported knowledge document kind is invalid.")
                .ToFailureResult<KnowledgeReference>()
        };
        return reference.ToValueOrThrow();
    }

    private static string CreateFrontmatter(
        IReadOnlyDictionary<string, JsonElement> metadata,
        KnowledgeDocument document)
    {
        var lines = new List<string>();
        foreach (var (key, value) in metadata.OrderBy(item => item.Key, StringComparer.Ordinal))
            lines.Add($"{key}: {value.GetRawText()}");
        if (!metadata.ContainsKey("type") && document.ConceptType is not null)
            lines.Add($"type: {JsonSerializer.Serialize(document.ConceptType)}");
        if (!metadata.ContainsKey("lifecycle"))
            lines.Add($"lifecycle: {document.Lifecycle}");
        return string.Join('\n', lines);
    }

    private static string? ReadFrontmatterScalar(string frontmatter, string name)
    {
        var match = Regex.Match(frontmatter, $@"(?m)^{Regex.Escape(name)}:\s*(.*?)\s*$");
        return match.Success ? match.Groups[1].Value.Trim('"') : null;
    }

    private static string? MetadataText(
        IReadOnlyDictionary<string, JsonElement> metadata,
        string key)
    {
        if (!metadata.TryGetValue(key, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        if (value.ValueKind == JsonValueKind.Array)
            return string.Join(' ', value.EnumerateArray().Select(item => item.ToString()));
        return value.ToString();
    }

    private static KnowledgeDocumentWriteResponse ToWriteResponse(KnowledgeDocument document, string contentHash) =>
        new(document.Id.Value, document.Reference.ToString(), document.Revision, contentHash);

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

    private KnowledgeImportEdge InsertEdge(KnowledgeImportEdge edge, DateTimeOffset createdAt)
    {
        if (ReadAliasDocumentId(edge.ToReference) is { } aliasedDocumentId)
            edge = edge with { ToReference = ReadReference(aliasedDocumentId), IsResolved = true };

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
        return edge;
    }

    private void AddChange(string operation, string reference, int? revision, string kind, DateTimeOffset now) =>
        Execute("""
            INSERT INTO knowledge_changes(operation, reference, revision, change_kind, changed_at)
            VALUES ($operation, $reference, $revision, $kind, $changed_at)
            """,
            ("$operation", operation),
            ("$reference", reference),
            ("$revision", (object?)revision ?? DBNull.Value),
            ("$kind", kind),
            ("$changed_at", Format(now)));

    private void QueueIndexingJob(
        Guid id,
        int revision,
        KnowledgeImportDocument document,
        DateTimeOffset now)
    {
        Execute("""
            UPDATE knowledge_indexing_jobs
            SET state = 'stale', completed_at = $completed_at
            WHERE document_id = $document_id AND state IN ('pending', 'processing')
            """,
            ("$completed_at", Format(now)),
            ("$document_id", id.ToString("D")));
        if (!RequiresEmbedding(document))
            return;
        Execute("""
            INSERT INTO knowledge_indexing_jobs(
                id, document_id, revision, content_hash, state, requested_at
            ) VALUES ($id, $document_id, $revision, $hash, 'pending', $requested_at)
            """,
            ("$id", GuidFactory.New().ToString("D")),
            ("$document_id", id.ToString("D")),
            ("$revision", revision),
            ("$hash", document.ContentHash),
            ("$requested_at", Format(now)));
    }

    private static bool RequiresEmbedding(KnowledgeImportDocument document) =>
        document.Owner == "source" || document.Kind == "Concept";

    private int ExecuteSearchCount(string where, SearchKnowledgeQuery query, string ftsQuery)
    {
        using var command = CreateCommand($"SELECT COUNT(*) {where}");
        AddSearchParameters(command, query, ftsQuery);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void AddSearchParameters(SqliteCommand command, SearchKnowledgeQuery query, string ftsQuery)
    {
        AddSearchScopeParameters(command, query);
        command.Parameters.AddWithValue("$text", query.Text);
        command.Parameters.AddWithValue("$fts", ftsQuery);
    }

    private static void AddSearchScopeParameters(SqliteCommand command, SearchKnowledgeQuery query)
    {
        command.Parameters.AddWithValue("$prefix", (object?)query.PathPrefix ?? DBNull.Value);
        command.Parameters.AddWithValue("$concept_type", (object?)query.ConceptType ?? DBNull.Value);
        command.Parameters.AddWithValue("$lifecycle", (object?)query.Lifecycle?.ToString() ?? DBNull.Value);
    }

    private int Count(string sql)
    {
        using var command = CreateCommand(sql);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private int Count(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = CreateCommand(sql);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private string[] ReadSources(string reference)
    {
        using var command = CreateCommand("""
            SELECT DISTINCT to_ref FROM knowledge_edges
            WHERE from_ref = $reference AND relation = 'derived_from'
            ORDER BY to_ref COLLATE BINARY
            """);
        command.Parameters.AddWithValue("$reference", reference);
        using var reader = command.ExecuteReader();
        var sources = new List<string>();
        while (reader.Read())
            sources.Add(reader.GetString(0));
        return sources.ToArray();
    }

    private string? ReadSourceState(Guid documentId)
    {
        using var command = CreateCommand(
            "SELECT state FROM knowledge_source_documents WHERE document_id = $id");
        command.Parameters.AddWithValue("$id", documentId.ToString("D"));
        return command.ExecuteScalar() as string;
    }

    private string[] ReadSearchWarnings()
    {
        var warnings = new List<string>();
        var pending = Count("SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE state = 'pending'");
        if (pending > 0)
            warnings.Add($"pending_embeddings:{pending}");
        var processing = Count("SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE state = 'processing'");
        if (processing > 0)
            warnings.Add($"processing_embeddings:{processing}");
        var failed = Count("SELECT COUNT(*) FROM knowledge_indexing_jobs WHERE state = 'failed'");
        if (failed > 0)
            warnings.Add($"failed_embeddings:{failed}");
        var unavailableSources = Count(
            "SELECT COUNT(*) FROM knowledge_source_documents WHERE state <> 'current'");
        if (unavailableSources > 0)
            warnings.Add($"unavailable_sources:{unavailableSources}");
        return warnings.ToArray();
    }

    private static string ReadTitle(string frontmatter, string reference)
    {
        var match = Regex.Match(frontmatter, @"(?m)^title:\s*(.*?)\s*$");
        if (!match.Success)
            return reference;
        var title = match.Groups[1].Value;
        return title.Length >= 2 && title[0] == '"' && title[^1] == '"'
            ? title[1..^1]
            : title;
    }

    private static string? Neighbor(
        KnowledgeRelationshipReadModel edge,
        string current,
        KnowledgeRelationshipDirection direction) =>
        direction switch
        {
            KnowledgeRelationshipDirection.Outgoing when edge.FromReference == current => edge.ToReference,
            KnowledgeRelationshipDirection.Incoming when edge.ToReference == current => edge.FromReference,
            KnowledgeRelationshipDirection.Both when edge.FromReference == current => edge.ToReference,
            KnowledgeRelationshipDirection.Both when edge.ToReference == current => edge.FromReference,
            _ => null
        };

    private static string FindSnippet(string markdown, string query, IReadOnlyList<string> terms)
    {
        var index = markdown.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            foreach (var term in terms)
            {
                index = markdown.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                    break;
            }
        }
        if (index < 0)
            index = 0;
        var start = Math.Max(0, index - 80);
        var length = Math.Min(240, markdown.Length - start);
        var snippet = markdown.Substring(start, length);
        return (start > 0 ? "…" : string.Empty)
            + snippet
            + (start + length < markdown.Length ? "…" : string.Empty);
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

    private void RefreshSourceState(KnowledgeImportDocument document, DateTimeOffset refreshedAt)
    {
        var stored = ReadDocument(document.Reference)!;
        Execute("""
            INSERT INTO knowledge_source_documents(document_id, source_path, source_hash, refreshed_at, state)
            VALUES ($id, $path, $hash, $refreshed, 'current')
            ON CONFLICT(document_id) DO UPDATE SET
                source_path = excluded.source_path,
                source_hash = excluded.source_hash,
                refreshed_at = excluded.refreshed_at,
                state = 'current'
            """,
            ("$id", stored.Id.ToString("D")),
            ("$path", document.SourcePath!),
            ("$hash", document.ContentHash),
            ("$refreshed", Format(refreshedAt)));
    }

    private void MarkMissingSourcesUnavailable(KnowledgeImportDocument[] documents, DateTimeOffset now)
    {
        var currentPaths = documents
            .Where(document => document.Owner == "source")
            .Select(document => document.SourcePath)
            .ToHashSet(StringComparer.Ordinal);
        using var command = CreateCommand("SELECT document_id, source_path FROM knowledge_source_documents");
        using var reader = command.ExecuteReader();
        var missing = new List<string>();
        while (reader.Read())
        {
            if (!currentPaths.Contains(reader.GetString(1)))
                missing.Add(reader.GetString(0));
        }
        reader.Close();
        foreach (var id in missing)
        {
            Execute("UPDATE knowledge_source_documents SET state = 'unavailable' WHERE document_id = $id",
                ("$id", id));
            AddChange("source_unavailable", ReadReference(Guid.Parse(id)), null, "source", now);
        }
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

    private StoredDocument? ReadDocument(Guid id)
    {
        using var command = CreateCommand("""
            SELECT id, reference, kind, markdown, metadata, raw_frontmatter, concept_type,
                   lifecycle, revision, content_hash, created_at, updated_at, embedding_state
            FROM knowledge_documents
            WHERE id = $id
            """);
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredDocument(reader) : null;
    }

    private Guid? ReadAliasDocumentId(string reference)
    {
        using var command = CreateCommand(
            "SELECT document_id FROM knowledge_aliases WHERE old_reference = $reference");
        command.Parameters.AddWithValue("$reference", reference);
        var value = command.ExecuteScalar() as string;
        return value is null ? null : Guid.Parse(value);
    }

    private List<KnowledgeRelationshipReadModel> ReadEdgesToTarget(
        string targetReference,
        string? relation,
        int limit)
    {
        using var command = CreateCommand("""
            SELECT id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                   evidence_location, context, anchor, original_target, resolved
            FROM knowledge_edges
            WHERE to_ref = $reference
              AND ($relation IS NULL OR relation = $relation)
            ORDER BY from_ref COLLATE BINARY, id COLLATE BINARY
            LIMIT $limit
            """);
        command.Parameters.AddWithValue("$reference", targetReference);
        command.Parameters.AddWithValue("$relation", (object?)relation ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var edges = new List<KnowledgeRelationshipReadModel>();
        while (reader.Read())
        {
            edges.Add(new KnowledgeRelationshipReadModel(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetInt32(11) == 1));
        }
        return edges;
    }

    private string[] ReadKnownReferences()
    {
        using var command = CreateCommand("""
            SELECT reference FROM knowledge_documents
            UNION
            SELECT old_reference FROM knowledge_aliases
            """);
        using var reader = command.ExecuteReader();
        var references = new List<string>();
        while (reader.Read())
            references.Add(reader.GetString(0));
        return references.ToArray();
    }

    private void ArchiveEdges(string reference, DateTimeOffset changedAt, bool includeIncoming = false)
    {
        var incomingClause = includeIncoming ? " OR to_ref = $reference" : string.Empty;
        Execute($"""
            INSERT INTO knowledge_edge_history(
                edge_id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                evidence_location, context, anchor, original_target, resolved, created_at, archived_at
            )
            SELECT id, from_ref, to_ref, relation, origin, evidence_ref, evidence_revision,
                   evidence_location, context, anchor, original_target, resolved, created_at, $archived_at
            FROM knowledge_edges
            WHERE evidence_ref = $reference OR from_ref = $reference{incomingClause}
            """,
            ("$reference", reference),
            ("$archived_at", Format(changedAt)));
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
        if (string.IsNullOrWhiteSpace(reference))
            return false;
        if (reference.StartsWith("source:", StringComparison.Ordinal))
            return KnowledgeReference.RepositorySource(reference["source:".Length..]).IsSuccess;
        if (!reference.StartsWith("concept:", StringComparison.Ordinal))
            return false;
        var value = reference["concept:".Length..];
        return KnowledgeReference.Concept(value).IsSuccess
            || KnowledgeReference.Index(value).IsSuccess
            || KnowledgeReference.Log(value).IsSuccess;
    }

    private string ReadReference(Guid id)
    {
        using var command = CreateCommand("SELECT reference FROM knowledge_documents WHERE id = $id");
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        return (string)command.ExecuteScalar()!;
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

    private int ExecuteWithResult(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = CreateCommand(sql);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery();
    }

    private static void SetCorpusMeta(
        SqliteConnection connection,
        SqliteDbTransaction transaction,
        string key,
        string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO knowledge_corpus_meta(key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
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

    private static string EncodeDocumentContinuation(Guid documentId, int revision, int nextLine) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{documentId:N}:{revision}:{nextLine}"));

    private static string EncodeFingerprintContinuation(long snapshot, int offset, string fingerprint) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}:{fingerprint}"));

    private static string SearchFingerprint(SearchKnowledgeQuery query, string model)
    {
        var input = JsonSerializer.Serialize(new
        {
            query.Text,
            query.Mode,
            query.PathPrefix,
            query.ConceptType,
            query.Lifecycle,
            query.PageSize,
            Model = model
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static string RelationshipHistoryFingerprint(GetKnowledgeRelationshipHistoryQuery query)
    {
        var input = JsonSerializer.Serialize(new
        {
            query.Reference,
            query.Direction,
            query.Relation,
            query.PageSize
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    private static bool TryDecodeFingerprintContinuation(
        string token,
        out long snapshot,
        out int offset,
        out string fingerprint)
    {
        snapshot = 0;
        offset = 0;
        fingerprint = string.Empty;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            if (parts.Length != 3
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out snapshot)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset)
                || snapshot < 0
                || offset <= 0
                || parts[2].Length != 64
                || !parts[2].All(Uri.IsHexDigit))
                return false;
            fingerprint = parts[2];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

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

    private static bool TryDecodeDocumentContinuation(
        string token,
        out Guid documentId,
        out int revision,
        out int nextLine)
    {
        documentId = Guid.Empty;
        revision = 0;
        nextLine = 0;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(token)).Split(':');
            return parts.Length == 3
                && Guid.TryParseExact(parts[0], "N", out documentId)
                && documentId != Guid.Empty
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out revision)
                && revision > 0
                && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out nextLine)
                && nextLine > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    private static string? FormatOrNull(DateTimeOffset? value) => value.HasValue ? Format(value.Value) : null;

    private sealed record SearchCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string RawFrontmatter);

    private sealed record VectorCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string RawFrontmatter,
        byte[]? Vector,
        int? Dimensions);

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
