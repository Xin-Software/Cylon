using System.Security.Cryptography;
using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Application.Auditing;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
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
        var db = transaction.Context;
        var pendingBytes = db.KnowledgeImportPreviews.Where(row => row.Payload != null).Sum(row => row.PayloadBytes);
        if (pendingBytes + bundle.ContentBytes > options.MaxPendingBytes)
            return Task.FromResult(new KnowledgeImportCapacityError().ToFailureResult<KnowledgeImportPreview>());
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
        var submission = submissionId.ToString("D");
        db.KnowledgeImportPreviews.Add(new KnowledgeImportPreviewModel
        {
            SubmissionId = submission,
            Fingerprint = bundle.Fingerprint,
            Preview = JsonSerializer.Serialize(preview),
            Baseline = ImportSnapshot(),
            ExpiresAt = Format(preview.ExpiresAt),
            Payload = JsonSerializer.Serialize(batch),
            PayloadBytes = bundle.ContentBytes
        });
        db.KnowledgeImportProvenance.AddRange(bundle.Batch.Documents.Select(document => new KnowledgeImportProvenanceModel
        {
            SubmissionId = submission,
            Reference = document.Reference,
            Path = document.SourcePath!,
            ContentHash = document.ContentHash,
            BundleRoot = bundle.BundleRoot,
            SubmittedBy = submittedBy,
            SubmittedAt = Format(now)
        }));
        db.SaveChanges();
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
        var db = transaction.Context;
        var submission = submissionId.ToString("D");
        var payload = PreviewRow(submissionId).Select(row => row.Payload).Single();
        var batch = JsonSerializer.Deserialize<KnowledgeImportBatch>(payload!)!;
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
            RefreshFts(id, document);
            var audit = await WriteImportAuditAsync(id, document, context, cancellationToken);
            if (!audit.IsSuccess)
                return audit.Error.ToFailureResult<KnowledgeImportPreview>();
            db.KnowledgeImportProvenance
                .Where(row => row.SubmissionId == submission && row.Reference == document.Reference)
                .ExecuteUpdate(update => update
                    .SetProperty(row => row.DocumentId, id.ToString("D"))
                    .SetProperty(row => row.ImportedAt, Format(context.Now)));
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
        var documentReferences = db.KnowledgeDocuments.Select(document => document.Reference);
        db.KnowledgeEdges.Where(edge => !edge.Resolved && documentReferences.Contains(edge.ToReference))
            .ExecuteUpdate(update => update.SetProperty(edge => edge.Resolved, true));

        // AddChange saves generated sequences before Snapshot reads them in this transaction.
        preview = preview with { Status = "applied", Outcome = new(imported, 0,
            preview.Documents.Length - imported, relationships, unresolved, Snapshot()) };
        StorePreview(preview);
        return preview.ToResult();
    }

    private KnowledgeImportPreview CheckPreviewSnapshot(KnowledgeImportPreview preview)
    {
        if (preview.Status != "previewed")
            return preview;
        var baseline = PreviewRow(preview.SubmissionId).Select(row => row.Baseline).Single();
        if (baseline == ImportSnapshot())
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
        var id = documentId.ToString("D");
        var bundleRoot = transaction.Context.KnowledgeImportProvenance
            .Where(row => row.DocumentId == id)
            .Select(row => row.BundleRoot).FirstOrDefault();
        if (bundleRoot is not null)
        {
            var repositoryRoot = Path.Combine(Path.DirectorySeparatorChar.ToString(), "__cylon_repository__");
            return bundleReader.ProjectEdges(Path.Combine(repositoryRoot, bundleRoot),
                document, ReadKnownReferences(), repositoryRoot);
        }
        return bundleReader.ProjectEdges(corpusOptions.BundlePath, document, ReadKnownReferences());
    }

    private List<KnowledgeImportEdge> ReadImportEdges() =>
        transaction.Context.KnowledgeEdges
            .Select(edge => new KnowledgeImportEdge(edge.FromReference, edge.ToReference, edge.Relation,
                edge.Origin, edge.Context, edge.EvidenceLocation, edge.Anchor, edge.OriginalTarget, edge.Resolved))
            .ToList();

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
        return PreviewRow(submissionId).Select(row => row.Preview).SingleOrDefault() is string json
            ? JsonSerializer.Deserialize<KnowledgeImportPreview>(json) : null;
    }

    private IQueryable<KnowledgeImportPreviewModel> PreviewRow(Guid submissionId)
    {
        var id = submissionId.ToString("D");
        return transaction.Context.KnowledgeImportPreviews.Where(row => row.SubmissionId == id);
    }

    private void ExpirePreviews(DateTimeOffset now)
    {
        var cutoff = Format(now);
        var expired = transaction.Context.KnowledgeImportPreviews
            .Where(row => row.Payload != null && string.Compare(row.ExpiresAt, cutoff) <= 0)
            .Select(row => row.Preview).ToList();
        foreach (var json in expired)
        {
            var preview = JsonSerializer.Deserialize<KnowledgeImportPreview>(json)!;
            StorePreview(preview with { Status = "expired" });
        }
    }

    private void StorePreview(KnowledgeImportPreview preview)
    {
        var json = JsonSerializer.Serialize(preview);
        PreviewRow(preview.SubmissionId).ExecuteUpdate(update => update
            .SetProperty(row => row.Preview, json)
            .SetProperty(row => row.Payload, (string?)null)
            .SetProperty(row => row.PayloadBytes, 0));
    }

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
        var db = transaction.Context;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void AppendRow(params object?[] values) => hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(values));

        // These legacy query strings are hash section markers, not executable SQL.
        // Changing their bytes invalidates previews stored by previous builds.
        hash.AppendData("SELECT COALESCE(MAX(sequence), 0) FROM knowledge_changes WHERE change_kind != 'indexing'"u8);
        AppendRow(KnowledgeChangeSnapshots.ReadContent(db));

        hash.AppendData("""
            SELECT id, reference, kind, markdown, metadata, raw_frontmatter, concept_type, lifecycle, content_hash
            FROM knowledge_documents ORDER BY reference COLLATE BINARY
            """u8);
        var documents = db.KnowledgeDocuments
            .OrderBy(row => EF.Functions.Collate(row.Reference, "BINARY"))
            .Select(row => new { row.Id, row.Reference, row.Kind, row.Markdown, row.Metadata,
                row.RawFrontmatter, row.ConceptType, row.Lifecycle, row.ContentHash });
        foreach (var row in documents)
            AppendRow(row.Id, row.Reference, row.Kind, row.Markdown, CanonicalMetadata(row.Metadata),
                row.RawFrontmatter, row.ConceptType, row.Lifecycle, row.ContentHash);

        hash.AppendData("SELECT old_reference, document_id FROM knowledge_aliases ORDER BY old_reference COLLATE BINARY"u8);
        var aliases = db.KnowledgeAliases
            .OrderBy(row => EF.Functions.Collate(row.OldReference, "BINARY"))
            .Select(row => new { row.OldReference, row.DocumentId });
        foreach (var row in aliases)
            AppendRow(row.OldReference, row.DocumentId);

        hash.AppendData("""
            SELECT from_ref, to_ref, relation, origin, evidence_ref, evidence_location, context, anchor, original_target
            FROM knowledge_edges ORDER BY from_ref, to_ref, relation, origin, evidence_ref, evidence_location,
                context, anchor, original_target
            """u8);
        var edges = db.KnowledgeEdges
            .OrderBy(row => row.FromReference).ThenBy(row => row.ToReference).ThenBy(row => row.Relation)
            .ThenBy(row => row.Origin).ThenBy(row => row.EvidenceReference).ThenBy(row => row.EvidenceLocation)
            .ThenBy(row => row.Context).ThenBy(row => row.Anchor).ThenBy(row => row.OriginalTarget)
            .Select(row => new
            {
                row.FromReference, row.ToReference, row.Relation, row.Origin, row.EvidenceReference,
                row.EvidenceLocation, row.Context, row.Anchor, row.OriginalTarget
            });
        foreach (var row in edges)
            AppendRow(row.FromReference, row.ToReference, row.Relation, row.Origin, row.EvidenceReference,
                row.EvidenceLocation, row.Context, row.Anchor, row.OriginalTarget);

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
