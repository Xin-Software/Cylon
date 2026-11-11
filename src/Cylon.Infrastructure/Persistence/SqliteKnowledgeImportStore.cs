using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore : IKnowledgeImportStore
{
    public Task<Result<KnowledgeImportPreview>> PreviewAsync(
        Guid submissionId, ParsedKnowledgeBundle bundle, DateTimeOffset now,
        KnowledgeImportOptions options, CancellationToken cancellationToken)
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
        return Task.FromResult(preview.ToResult());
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
        stored.Markdown == document.Markdown && stored.MetadataJson == document.MetadataJson
        && stored.RawFrontmatter == document.RawFrontmatter && stored.Kind == document.Kind
        && stored.ConceptType == document.ConceptType && stored.Lifecycle == document.Lifecycle;

    private string ImportSnapshot()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var sql in new[]
        {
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
            using var command = CreateCommand(sql);
            using var reader = command.ExecuteReader();
            var rows = new List<object?[]>();
            while (reader.Read())
                rows.Add(Enumerable.Range(0, reader.FieldCount)
                    .Select(index => reader.IsDBNull(index) ? null : reader.GetValue(index)).ToArray());
            hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(rows)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
