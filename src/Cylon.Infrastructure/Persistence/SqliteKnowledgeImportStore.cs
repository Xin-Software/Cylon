using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore : IKnowledgeImportStore
{
    public Task<Result<KnowledgeImportPreview>> PreviewAsync(
        Guid submissionId, ParsedKnowledgeBundle bundle, DateTimeOffset now,
        string submittedBy, KnowledgeImportOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExpirePreviews(now);
        var existing = ReadPreview(submissionId);
        if (existing is not null)
            return Task.FromResult(existing.Fingerprint == bundle.Fingerprint
                ? existing.ToResult()
                : new BusinessRuleViolationError("The submission ID already identifies different input.")
                    .ToFailureResult<KnowledgeImportPreview>());
        using (var capacity = CreateCommand(
            "SELECT COALESCE(SUM(payload_bytes), 0) FROM knowledge_import_previews WHERE payload IS NOT NULL"))
        {
            if (Convert.ToInt64(capacity.ExecuteScalar()) + bundle.ContentBytes > options.MaxPendingBytes)
                return Task.FromResult(new KnowledgeImportCapacityError().ToFailureResult<KnowledgeImportPreview>());
        }
        var decisions = bundle.Batch.Documents.Select(document =>
        {
            var stored = ReadDocument(document.Reference);
            return new KnowledgeImportDocumentDecision(document.Reference,
                stored is null ? "new" : stored.Reference != document.Reference ? "ignored_alias"
                : SameDocument(stored, document) ? "identical" : "conflict");
        }).ToArray();
        var ignored = decisions.Where(item => item.Disposition == "ignored_alias")
            .Select(item => item.Reference).ToHashSet(StringComparer.Ordinal);
        var known = ReadKnownReferences().Concat(bundle.Batch.Documents
            .Where(item => !ignored.Contains(item.Reference)).Select(item => item.Reference))
            .ToHashSet(StringComparer.Ordinal);
        var edges = bundle.Batch.Edges.Where(edge => !ignored.Contains(edge.FromReference))
            .Select(edge => CanonicalEdge(edge, known)).Distinct().ToArray();
        var storedEdges = ReadImportEdges().Where(edge => edge.Origin is not ("AuthoredAssertion" or "InferredProposal"))
            .Select(edge => CanonicalEdge(edge, known) with { IsResolved = false }).ToHashSet();
        decisions = decisions.Select(decision => decision.Disposition == "identical"
            && !storedEdges.Where(edge => edge.FromReference == decision.Reference).ToHashSet().SetEquals(
                edges.Where(edge => edge.FromReference == decision.Reference).Select(edge => edge with { IsResolved = false }))
                ? decision with { Disposition = "conflict" } : decision).ToArray();
        var preview = new KnowledgeImportPreview(submissionId, bundle.Fingerprint, bundle.BundleRoot,
            "previewed", now, now.Add(options.PreviewLifetime), decisions,
            edges.Where(edge => !edge.IsResolved).Select(edge =>
                new KnowledgeImportWarning(edge.FromReference, edge.ToReference, edge.Location, edge.OriginalTarget)).ToArray());
        var batch = new KnowledgeImportBatch(
            bundle.Batch.Documents.Where(document => !ignored.Contains(document.Reference)).ToArray(), edges);
        Execute("""
            INSERT INTO knowledge_import_previews(
                submission_id, fingerprint, preview, baseline, expires_at, payload, payload_bytes)
            VALUES ($id, $fingerprint, $preview, $baseline, $expires, $payload, $bytes)
            """,
            ("$id", submissionId.ToString("D")), ("$fingerprint", bundle.Fingerprint),
            ("$preview", JsonSerializer.Serialize(preview)), ("$baseline", ImportSnapshot()),
            ("$expires", Format(preview.ExpiresAt)), ("$payload", JsonSerializer.Serialize(batch)),
            ("$bytes", bundle.ContentBytes));
        foreach (var document in bundle.Batch.Documents)
            Execute("""
                INSERT INTO knowledge_import_provenance(
                    submission_id, reference, path, content_hash, bundle_root, submitted_by, submitted_at)
                VALUES ($submission, $reference, $path, $hash, $root, $actor, $now)
                """, ("$submission", submissionId.ToString("D")), ("$reference", document.Reference),
                ("$path", document.SourcePath!), ("$hash", document.ContentHash), ("$root", bundle.BundleRoot),
                ("$actor", submittedBy), ("$now", Format(now)));
        return Task.FromResult(preview.ToResult());
    }

    public Task<Result<KnowledgeImportPreview>> ReadPreviewAsync(
        Guid submissionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExpirePreviews(now);
        var preview = ReadPreview(submissionId);
        if (preview is null)
            return Task.FromResult(Error.NotFound("Knowledge import", submissionId.ToString("D"))
                .ToFailureResult<KnowledgeImportPreview>());
        return Task.FromResult(CheckPreviewSnapshot(preview).ToResult());
    }

    public async Task<Result<KnowledgeImportPreview>> ApplyPreviewAsync(
        Guid submissionId, KnowledgeMutationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExpirePreviews(context.Now);
        var preview = ReadPreview(submissionId);
        if (preview is null)
            return Error.NotFound("Knowledge import", submissionId.ToString("D"))
                .ToFailureResult<KnowledgeImportPreview>();
        preview = CheckPreviewSnapshot(preview);
        if (preview.Status != "previewed")
            return preview.ToResult();
        if (preview.Documents.Any(item => item.Disposition == "conflict"))
            return new BusinessRuleViolationError(
                $"The preview contains conflicting current document references: {string.Join(", ", preview.Documents.Where(item => item.Disposition == "conflict").Select(item => item.Reference))}.")
                .ToFailureResult<KnowledgeImportPreview>();
        KnowledgeImportBatch batch;
        using (var command = CreateCommand(
            "SELECT payload FROM knowledge_import_previews WHERE submission_id = $id"))
        {
            command.Parameters.AddWithValue("$id", submissionId.ToString("D"));
            batch = JsonSerializer.Deserialize<KnowledgeImportBatch>((string)command.ExecuteScalar()!)!;
        }
        var imported = 0;
        foreach (var document in batch.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadDocument(document.Reference) is not null)
                continue;
            var id = GuidFactory.New();
            InsertDocument(id, document, 1, context.Now, null,
                RequiresEmbedding(document) ? "pending" : "not_applicable");
            InsertRevision(id, document, 1, context.Actor, context.Now, "imported");
            AddChange("imported", document.Reference, 1, "content", context.Now);
            QueueIndexingJob(id, 1, document, context.Now);
            RefreshFts(document);
            var audit = await WriteImportAuditAsync(id, document, context, cancellationToken);
            if (!audit.IsSuccess)
                return audit.Error.ToFailureResult<KnowledgeImportPreview>();
            Execute("""
                UPDATE knowledge_import_provenance SET document_id = $id, imported_at = $now
                WHERE submission_id = $submission AND reference = $reference
                """, ("$id", id.ToString("D")), ("$now", Format(context.Now)),
                ("$submission", submissionId.ToString("D")), ("$reference", document.Reference));
            imported++;
        }
        var known = ReadKnownReferences().ToHashSet(StringComparer.Ordinal);
        var storedEdges = ReadImportEdges().Select(edge => CanonicalEdge(edge, known)).ToHashSet();
        var relationships = 0;
        var unresolved = 0;
        foreach (var edge in batch.Edges.Select(edge => CanonicalEdge(edge, known)))
        {
            if (!edge.IsResolved)
                unresolved++;
            if (!storedEdges.Add(edge))
                continue;
            InsertEdge(edge, context.Now);
            AddChange("imported", edge.FromReference, ReadDocument(edge.FromReference)?.Revision,
                "relationship", context.Now);
            relationships++;
        }
        Execute("""
            UPDATE knowledge_edges SET resolved = 1
            WHERE resolved = 0 AND to_ref IN (SELECT reference FROM knowledge_documents)
            """);
        preview = preview with { Status = "applied", Outcome = new(imported, 0,
            preview.Documents.Length - imported, relationships, unresolved, Snapshot()) };
        StorePreview(preview);
        return preview.ToResult();
    }

    private KnowledgeImportPreview CheckPreviewSnapshot(KnowledgeImportPreview preview)
    {
        if (preview.Status != "previewed")
            return preview;
        using var command = CreateCommand(
            "SELECT baseline FROM knowledge_import_previews WHERE submission_id = $id");
        command.Parameters.AddWithValue("$id", preview.SubmissionId.ToString("D"));
        if ((string)command.ExecuteScalar()! == ImportSnapshot())
            return preview;
        preview = preview with { Status = "stale" };
        StorePreview(preview);
        return preview;
    }

    public Task<Result<Unit>> CleanupPreviewsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExpirePreviews(now);
        return Task.FromResult(Unit.Value.ToResult());
    }

    private Result<KnowledgeImportEdge[]> ProjectDocumentEdges(KnowledgeImportDocument document, Guid documentId)
    {
        using var command = CreateCommand(
            "SELECT bundle_root FROM knowledge_import_provenance WHERE document_id = $id LIMIT 1");
        command.Parameters.AddWithValue("$id", documentId.ToString("D"));
        if (command.ExecuteScalar() is string bundleRoot)
        {
            var repositoryRoot = Path.Combine(Path.DirectorySeparatorChar.ToString(), "__cylon_repository__");
            return bundleReader.ProjectEdges(Path.Combine(repositoryRoot, bundleRoot),
                document, ReadKnownReferences(), repositoryRoot);
        }
        return bundleReader.ProjectEdges(corpusOptions.BundlePath, document, ReadKnownReferences());
    }

    private List<KnowledgeImportEdge> ReadImportEdges()
    {
        using var command = CreateCommand("""
            SELECT from_ref, to_ref, relation, origin, context, evidence_location, anchor, original_target, resolved
            FROM knowledge_edges
            """);
        using var reader = command.ExecuteReader();
        var edges = new List<KnowledgeImportEdge>();
        while (reader.Read())
            edges.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetBoolean(8)));
        return edges;
    }

    private Task<Result<Unit>> WriteImportAuditAsync(
        Guid id, KnowledgeImportDocument document, KnowledgeMutationContext context, CancellationToken cancellationToken)
    {
        var path = document.Reference["concept:".Length..];
        var kind = Enum.Parse<KnowledgeDocumentKind>(document.Kind);
        var reference = kind switch
        {
            KnowledgeDocumentKind.Index => KnowledgeReference.Index(path),
            KnowledgeDocumentKind.Log => KnowledgeReference.Log(path),
            _ => KnowledgeReference.Concept(path)
        };
        var aggregate = KnowledgeDocument.New(new(id), reference.Value!, kind, document.Markdown,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(document.MetadataJson), document.ConceptType,
            Enum.Parse<KnowledgeDocumentLifecycle>(document.Lifecycle), 1, context.Now, null).Value!;
        var @event = new KnowledgeDocumentCreated(aggregate, context);
        var actorId = context.Attribution is null
            ? new Cylon.Domain.WorkActors.WorkActorId(Guid.Parse(context.Actor))
            : (Cylon.Domain.WorkActors.WorkActorId?)null;
        return auditLog.AppendAsync(new AuditEntry(GuidFactory.New(), "KnowledgeDocument", id, 1,
            actorId, context.Now, typeof(KnowledgeDocumentCreated).FullName!, 2,
            JsonSerializer.Serialize(@event))
        {
            Attribution = context.Attribution ?? Cylon.Domain.CallerAttribution.UnknownLegacy()
        }, cancellationToken);
    }

    private KnowledgeImportPreview? ReadPreview(Guid submissionId)
    {
        using var command = CreateCommand(
            "SELECT preview FROM knowledge_import_previews WHERE submission_id = $id");
        command.Parameters.AddWithValue("$id", submissionId.ToString("D"));
        return command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<KnowledgeImportPreview>(json) : null;
    }

    private void ExpirePreviews(DateTimeOffset now)
    {
        var expired = new List<KnowledgeImportPreview>();
        using (var command = CreateCommand(
            "SELECT preview FROM knowledge_import_previews WHERE payload IS NOT NULL AND expires_at <= $now"))
        {
            command.Parameters.AddWithValue("$now", Format(now));
            using var reader = command.ExecuteReader();
            while (reader.Read())
                expired.Add(JsonSerializer.Deserialize<KnowledgeImportPreview>(reader.GetString(0))!);
        }
        foreach (var preview in expired)
            StorePreview(preview with { Status = "expired" });
    }

    private void StorePreview(KnowledgeImportPreview preview) =>
        Execute("""
            UPDATE knowledge_import_previews SET preview = $preview, payload = NULL, payload_bytes = 0
            WHERE submission_id = $id
            """, ("$preview", JsonSerializer.Serialize(preview)), ("$id", preview.SubmissionId.ToString("D")));

    private KnowledgeImportEdge CanonicalEdge(KnowledgeImportEdge edge, HashSet<string> known)
    {
        var target = ReadDocument(edge.ToReference);
        return edge with { ToReference = target?.Reference ?? edge.ToReference,
            IsResolved = target is not null || known.Contains(edge.ToReference) };
    }

    private static bool SameDocument(StoredDocument stored, KnowledgeImportDocument document) =>
        stored.Markdown == document.Markdown && SameMetadata(stored.MetadataJson, document.MetadataJson)
        && stored.RawFrontmatter == document.RawFrontmatter && stored.Kind == document.Kind
        && stored.ConceptType == document.ConceptType && stored.Lifecycle == document.Lifecycle;

    private static bool SameMetadata(string first, string second)
    {
        using var left = JsonDocument.Parse(first);
        using var right = JsonDocument.Parse(second);
        return JsonElement.DeepEquals(left.RootElement, right.RootElement);
    }

    private static string CanonicalMetadata(string json)
    {
        using var document = JsonDocument.Parse(json);
        object CanonicalValue(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal)
                .ToDictionary(property => property.Name, property => CanonicalValue(property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select(CanonicalValue).ToArray(),
            _ => element.Clone()
        };
        return JsonSerializer.Serialize(CanonicalValue(document.RootElement));
    }

    private string ImportSnapshot()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const string changeSnapshotFingerprint =
            "SELECT COALESCE(MAX(sequence), 0) FROM knowledge_changes WHERE change_kind != 'indexing'";
        foreach (var sql in new[]
        {
            changeSnapshotFingerprint,
            """
            SELECT id, reference, kind, markdown, metadata, raw_frontmatter, concept_type, lifecycle, content_hash
            FROM knowledge_documents ORDER BY reference COLLATE BINARY
            """,
            "SELECT old_reference, document_id FROM knowledge_aliases ORDER BY old_reference COLLATE BINARY",
            """
            SELECT from_ref, to_ref, relation, origin, evidence_ref, evidence_location, context, anchor, original_target
            FROM knowledge_edges ORDER BY from_ref, to_ref, relation, origin, evidence_ref, evidence_location,
                context, anchor, original_target
            """
        })
        {
            hash.AppendData(Encoding.UTF8.GetBytes(sql));
            if (sql == changeSnapshotFingerprint)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                    new object?[] { KnowledgeChangeSnapshots.ReadContent(transaction.Context) })));
                continue;
            }

            using var command = CreateCommand(sql);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = Enumerable.Range(0, reader.FieldCount)
                    .Select(index => reader.IsDBNull(index) ? null : reader.GetName(index) == "metadata"
                        ? CanonicalMetadata(reader.GetString(index)) : reader.GetValue(index)).ToArray();
                hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row)));
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
