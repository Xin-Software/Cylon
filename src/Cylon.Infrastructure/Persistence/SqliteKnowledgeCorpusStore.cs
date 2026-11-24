using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cylon.Application;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore(
    SqliteTransaction transaction, bool captureWorkspaceEvents = false)
    : IKnowledgeCorpusStore
{
    private const int EdgeHistoryArchiveBatchSize = 64;

    public Task<Result<KnowledgeDocument?>> LoadForMutationAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId == Guid.Empty)
            return Task.FromResult(Error.Validation("A knowledge document ID is required.")
                .ToFailureResult<KnowledgeDocument?>());

        var stored = SqliteKnowledgeRows.ReadDocument(transaction.Context, documentId);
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

        var documentResult = KnowledgeDocument.New(
            new KnowledgeDocumentId(stored.Id),
            parsedReference,
            kind,
            stored.Markdown,
            stored.Title,
            stored.Description,
            stored.Tags,
            stored.Sources.Select(source => new KnowledgeDocumentSource(
                source.Resource, source.CitationId, source.Title)).ToArray(),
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
        IReadOnlyList<KnowledgeConceptRelationship> relationships,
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
        if (SqliteKnowledgeRows.ReadDocument(transaction.Context, document.Reference.ToString()) is not null)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{document.Reference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (!AreValidCreateRelationships(document.Id.Value, relationships))
            return Task.FromResult(Error.Validation("Knowledge relationships require existing target IDs, nonempty relations, and unique target-relation pairs.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var targetIds = relationships.Select(relationship => relationship.TargetId.ToString("D"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var targets = transaction.Context.KnowledgeDocuments.AsNoTracking()
            .Where(target => targetIds.Contains(target.Id)
                && target.Kind == KnowledgeDocumentKind.Concept.ToString())
            .Select(target => new { target.Id, target.Reference })
            .ToArray();
        if (targets.Length != targetIds.Length)
            return Task.FromResult(Error.Validation("Every relationship target must be an existing concept.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        var targetReferences = targets.ToDictionary(target => target.Id, target => target.Reference, StringComparer.Ordinal);

        var storedDocument = ToStorageDocument(document);
        try
        {
            InsertDocument(
                document.Id.Value,
                storedDocument,
                document.Revision,
                document.CreatedAt,
                document.UpdatedAt,
                RequiresEmbedding(storedDocument) ? "pending" : "not_applicable");
            ReplaceCurrentFields(document.Id.Value, storedDocument);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{document.Reference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        }
        InsertRevision(
            document.Id.Value,
            storedDocument,
            document.Revision,
            actor,
            document.CreatedAt,
            "created");
        SqliteKnowledgeRows.AddChange(
            transaction.Context, "created", document.Reference.ToString(), document.Revision, "content", document.CreatedAt);
        QueueIndexingJob(document.Id.Value, document.Revision, storedDocument, document.CreatedAt);
        RefreshFts(document.Id.Value, storedDocument);
        if (relationships.Count > 0)
        {
            transaction.Context.KnowledgeEdges.AddRange(relationships.Select(relationship =>
            {
                var targetId = relationship.TargetId.ToString("D");
                return new KnowledgeEdgeModel
                {
                    Id = GuidFactory.New().ToString("D"),
                    FromReference = document.Reference.ToString(),
                    ToReference = targetReferences[targetId],
                    Relation = relationship.Relation,
                    Origin = KnowledgeRelationshipOrigin.AuthoredAssertion.ToString(),
                    EvidenceReference = document.Reference.ToString(),
                    EvidenceRevision = document.Revision,
                    Context = "Explicit relationship supplied during concept creation.",
                    Resolved = true,
                    CreatedAt = Format(document.CreatedAt)
                };
            }));
            transaction.Context.SaveChanges();
        }
        transaction.Context.KnowledgeEdges
            .Where(edge => edge.ToReference == document.Reference.ToString())
            .ExecuteUpdate(update => update.SetProperty(edge => edge.Resolved, true));
        CaptureEvent(document.Id.Value, creating: true);
        return Task.FromResult(ToWriteResponse(document, storedDocument.ContentHash).ToResult());
    }

    private static bool AreValidCreateRelationships(
        Guid documentId,
        IReadOnlyList<KnowledgeConceptRelationship>? relationships)
    {
        if (relationships is null)
            return false;
        var pairs = new HashSet<(Guid TargetId, string Relation)>();
        foreach (var relationship in relationships)
        {
            if (relationship is null
                || relationship.TargetId == Guid.Empty
                || relationship.TargetId == documentId
                || string.IsNullOrWhiteSpace(relationship.Relation)
                || !pairs.Add((relationship.TargetId, relationship.Relation)))
                return false;
        }
        return true;
    }

    public Task<Result<KnowledgeDocumentWriteResponse>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string operation,
        string actor,
        CancellationToken cancellationToken = default) =>
        SaveDocumentAsync(document, expectedRevision, operation, actor, captureAfterSave: true, cancellationToken);

    private Task<Result<KnowledgeDocumentWriteResponse>> SaveDocumentAsync(
        KnowledgeDocument document, int expectedRevision, string operation, string actor, bool captureAfterSave,
        CancellationToken cancellationToken)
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

        var current = SqliteKnowledgeRows.ReadDocument(transaction.Context, document.Id.Value);
        if (current is null)
            return Task.FromResult(Error.NotFound("Knowledge document", document.Id.Value.ToString("D"))
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (captureWorkspaceEvents && EventParents(document.Id.Value).Length > 1)
            return Task.FromResult(new BusinessRuleViolationError("Resolve the knowledge document fork before changing it.")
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
        if (operation is not ("updated" or "moved" or "relationship_added" or "relationship_removed"))
            return Task.FromResult(Error.Validation("The knowledge write operation is invalid.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var previousReference = current.Reference;
        var nextReference = document.Reference.ToString();
        var resolved = SqliteKnowledgeRows.ReadDocument(transaction.Context, nextReference);
        if (resolved is not null && resolved.Id != document.Id.Value)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (ReadAliasDocumentId(nextReference) is { } aliasDocumentId && aliasDocumentId != document.Id.Value)
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge alias already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var storedDocument = ToStorageDocument(document);
        var context = transaction.Context;
        int changedRows;
        try
        {
            changedRows = context.KnowledgeDocuments
                .Where(item => item.Id == document.Id.Value.ToString("D")
                    && item.Revision == expectedRevision)
                .ExecuteUpdate(update => update
                    .SetProperty(item => item.Reference, nextReference)
                    .SetProperty(item => item.Markdown, storedDocument.Markdown)
                    .SetProperty(item => item.Title, storedDocument.Title)
                    .SetProperty(item => item.Description, storedDocument.Description)
                    .SetProperty(item => item.Lifecycle, storedDocument.Lifecycle)
                    .SetProperty(item => item.Revision, document.Revision)
                    .SetProperty(item => item.UpdatedAt, Format(document.UpdatedAt!.Value))
                    .SetProperty(item => item.ContentHash, storedDocument.ContentHash)
                    .SetProperty(item => item.EmbeddingState,
                        RequiresEmbedding(storedDocument) ? "pending" : "not_applicable"));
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

        ReplaceCurrentFields(document.Id.Value, storedDocument);

        if (!string.Equals(previousReference, nextReference, StringComparison.Ordinal))
        {
            ArchiveEdges(previousReference, document.UpdatedAt!.Value, includeIncoming: true);
            if (!context.KnowledgeAliases.Any(alias => alias.OldReference == previousReference))
            {
                context.KnowledgeAliases.Add(new KnowledgeAliasModel
                {
                    OldReference = previousReference,
                    DocumentId = document.Id.Value.ToString("D"),
                    CreatedAt = Format(document.UpdatedAt!.Value)
                });
                context.SaveChanges();
            }
            context.KnowledgeEdges
                .Where(edge => edge.EvidenceReference == previousReference)
                .ExecuteUpdate(update => update
                    .SetProperty(edge => edge.FromReference, nextReference)
                    .SetProperty(edge => edge.EvidenceReference, nextReference)
                    .SetProperty(edge => edge.EvidenceRevision, document.Revision));
            context.KnowledgeEdges
                .Where(edge => edge.FromReference == previousReference)
                .ExecuteUpdate(update => update.SetProperty(edge => edge.FromReference, nextReference));
            context.KnowledgeEdges
                .Where(edge => edge.ToReference == previousReference)
                .ExecuteUpdate(update => update.SetProperty(edge => edge.ToReference, nextReference));
            SqliteKnowledgeRows.AddChange(
                transaction.Context, "moved", previousReference, document.Revision, "reference", document.UpdatedAt.Value);
        }
        context.KnowledgeEdges
            .Where(edge => edge.ToReference == nextReference)
            .ExecuteUpdate(update => update.SetProperty(edge => edge.Resolved, true));

        InsertRevision(
            document.Id.Value,
            storedDocument,
            document.Revision,
            actor,
            document.UpdatedAt!.Value,
            operation);
        SqliteKnowledgeRows.AddChange(
            transaction.Context,
            operation,
            nextReference,
            document.Revision,
            operation is "relationship_added" or "relationship_removed" ? "relationship" : "content",
            document.UpdatedAt.Value);
        QueueIndexingJob(document.Id.Value, document.Revision, storedDocument, document.UpdatedAt.Value);
        RefreshFts(document.Id.Value, storedDocument);
        if (captureAfterSave)
            CaptureEvent(document.Id.Value);
        return Task.FromResult(ToWriteResponse(document, storedDocument.ContentHash).ToResult());
    }

    public async Task<Result<KnowledgeRelationshipReadModel>> AddRelationshipAsync(
        KnowledgeDocument document,
        int expectedRevision,
        Guid targetId,
        string relation,
        string actor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Error.Validation("Knowledge writes require an active unit of work.")
                .ToFailureResult<KnowledgeRelationshipReadModel>();
        if (targetId == Guid.Empty || string.IsNullOrWhiteSpace(relation))
            return Error.Validation("A relationship requires a target ID and nonempty relation.")
                .ToFailureResult<KnowledgeRelationshipReadModel>();

        var target = SqliteKnowledgeRows.ReadDocument(transaction.Context, targetId);
        if (target is null || target.Kind != KnowledgeDocumentKind.Concept.ToString())
            return Error.NotFound("Knowledge concept", targetId.ToString("D"))
                .ToFailureResult<KnowledgeRelationshipReadModel>();

        var sourceReference = document.Reference.ToString();
        if (transaction.Context.KnowledgeEdges.AsNoTracking().Any(edge =>
                edge.FromReference == sourceReference
                && edge.ToReference == target.Reference
                && edge.Relation == relation))
            return new BusinessRuleViolationError("The knowledge relationship already exists.")
                .ToFailureResult<KnowledgeRelationshipReadModel>();

        var saved = await SaveDocumentAsync(
            document,
            expectedRevision,
            "relationship_added",
            actor,
            captureAfterSave: false,
            cancellationToken);
        if (!saved.IsSuccess)
            return saved.Error.ToFailureResult<KnowledgeRelationshipReadModel>();

        var changedAt = document.UpdatedAt!.Value;
        var edge = new KnowledgeEdgeModel
        {
            Id = GuidFactory.New().ToString("D"),
            FromReference = sourceReference,
            ToReference = target.Reference,
            Relation = relation,
            Origin = KnowledgeRelationshipOrigin.AuthoredAssertion.ToString(),
            EvidenceReference = sourceReference,
            EvidenceRevision = document.Revision,
            Context = "Explicit relationship added through the relationship API.",
            Resolved = true,
            CreatedAt = Format(changedAt)
        };
        transaction.Context.KnowledgeEdges.Add(edge);
        transaction.Context.SaveChanges();
        transaction.Context.KnowledgeEdgeHistory.Add(ToHistoryModel(edge, changedAt));
        transaction.Context.SaveChanges();
        CaptureEvent(document.Id.Value);
        return SqliteKnowledgeRows.ToRelationshipReadModel(edge).ToResult();
    }

    public async Task<Result<KnowledgeDocumentWriteResponse>> RemoveRelationshipAsync(
        KnowledgeDocument document,
        int expectedRevision,
        Guid targetId,
        string relation,
        string actor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Error.Validation("Knowledge writes require an active unit of work.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>();
        if (targetId == Guid.Empty || string.IsNullOrWhiteSpace(relation))
            return Error.Validation("A relationship requires a target ID and nonempty relation.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>();

        var target = SqliteKnowledgeRows.ReadDocument(transaction.Context, targetId);
        if (target is null || target.Kind != KnowledgeDocumentKind.Concept.ToString())
            return Error.NotFound("Knowledge concept", targetId.ToString("D"))
                .ToFailureResult<KnowledgeDocumentWriteResponse>();

        var sourceReference = document.Reference.ToString();
        var matches = transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.FromReference == sourceReference
                && edge.ToReference == target.Reference
                && edge.Relation == relation)
            .OrderBy(edge => edge.Id)
            .Take(2)
            .ToArray();
        if (matches.Length == 0)
            return Error.NotFound("Knowledge relationship", $"{sourceReference} -> {target.Reference} ({relation})")
                .ToFailureResult<KnowledgeDocumentWriteResponse>();
        if (matches.Length > 1)
            return new BusinessRuleViolationError("Multiple matching knowledge relationships exist.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>();

        var saved = await SaveDocumentAsync(
            document,
            expectedRevision,
            "relationship_removed",
            actor,
            captureAfterSave: false,
            cancellationToken);
        if (!saved.IsSuccess)
            return saved;

        var deleted = transaction.Context.KnowledgeEdges
            .Where(edge => edge.Id == matches[0].Id)
            .ExecuteDelete();
        if (deleted != 1)
            return new ConcurrencyError("The knowledge relationship is no longer current.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>();
        transaction.Context.KnowledgeEdgeHistory.Add(ToHistoryModel(matches[0], document.UpdatedAt!.Value));
        transaction.Context.SaveChanges();
        CaptureEvent(document.Id.Value);
        return saved;
    }

    private void InsertDocument(
        Guid id,
        StoredKnowledgeDocument document,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt,
        string indexingState)
    {
        var context = transaction.Context;
        context.KnowledgeDocuments.Add(new KnowledgeDocumentModel
        {
            Id = id.ToString("D"),
            Reference = document.Reference,
            Kind = document.Kind,
            Markdown = document.Markdown,
            Title = document.Title,
            Description = document.Description,
            Lifecycle = document.Lifecycle,
            Revision = revision,
            CreatedAt = Format(createdAt),
            UpdatedAt = FormatOrNull(updatedAt),
            ContentHash = document.ContentHash,
            Owner = "concept",
            EmbeddingState = indexingState
        });
        context.SaveChanges();
    }

    private void ReplaceCurrentFields(Guid id, StoredKnowledgeDocument document)
    {
        var context = transaction.Context;
        var documentId = id.ToString("D");
        context.KnowledgeTypes.Where(item => item.DocumentId == documentId).ExecuteDelete();
        context.KnowledgeDocumentTags.Where(item => item.DocumentId == documentId).ExecuteDelete();
        context.KnowledgeDocumentSources.Where(item => item.DocumentId == documentId).ExecuteDelete();

        if (document.ConceptType is { } type)
            context.KnowledgeTypes.Add(new KnowledgeTypeModel { DocumentId = documentId, Type = type });

        for (var position = 0; position < document.Tags.Length; position++)
        {
            var tag = document.Tags[position];
            context.Database.ExecuteSqlInterpolated(
                $"INSERT OR IGNORE INTO knowledge_tags(tag) VALUES ({tag})");
            context.KnowledgeDocumentTags.Add(new KnowledgeDocumentTagModel
            {
                DocumentId = documentId,
                Tag = tag,
                Position = position
            });
        }

        for (var position = 0; position < document.Sources.Length; position++)
        {
            var source = document.Sources[position];
            context.Database.ExecuteSqlInterpolated(
                $"INSERT OR IGNORE INTO knowledge_sources(resource) VALUES ({source.Resource})");
            context.KnowledgeDocumentSources.Add(new KnowledgeDocumentSourceModel
            {
                DocumentId = documentId,
                Resource = source.Resource,
                CitationId = source.CitationId,
                Title = source.Title,
                Position = position
            });
        }
        context.SaveChanges();
    }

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

    private static StoredKnowledgeDocument ToStorageDocument(KnowledgeDocument document)
    {
        var contentHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(document.Markdown))).ToLowerInvariant();
        return new StoredKnowledgeDocument(
            document.Reference.ToString(),
            document.Kind.ToString(),
            document.Markdown,
            document.Title,
            document.Description,
            document.ConceptType,
            document.Lifecycle.ToString(),
            contentHash,
            document.Tags.ToArray(),
            document.Sources.Select(source => new KnowledgeSourceLink(
                source.Resource, source.CitationId, source.Title)).ToArray());
    }

    private static KnowledgeDocumentWriteResponse ToWriteResponse(KnowledgeDocument document, string contentHash) =>
        new(document.Id.Value, document.Reference.ToString(), document.Revision, contentHash);

    private void InsertRevision(
        Guid id,
        StoredKnowledgeDocument document,
        int revision,
        string actor,
        DateTimeOffset changedAt,
        string operation)
    {
        transaction.Context.KnowledgeRevisions.Add(new KnowledgeRevisionModel
        {
            DocumentId = id.ToString("D"),
            Revision = revision,
            Reference = document.Reference,
            Markdown = document.Markdown,
            Title = document.Title,
            Description = document.Description,
            Type = document.ConceptType,
            Lifecycle = document.Lifecycle,
            ContentHash = document.ContentHash,
            Actor = actor,
            ChangedAt = Format(changedAt),
            Operation = operation
        });
        transaction.Context.SaveChanges();
        transaction.Context.KnowledgeRevisionTags.AddRange(document.Tags.Select((tag, position) =>
            new KnowledgeRevisionTagModel
            {
                DocumentId = id.ToString("D"),
                Revision = revision,
                Tag = tag,
                Position = position
            }));
        transaction.Context.KnowledgeRevisionSources.AddRange(document.Sources.Select((source, position) =>
            new KnowledgeRevisionSourceModel
            {
                DocumentId = id.ToString("D"),
                Revision = revision,
                Resource = source.Resource,
                CitationId = source.CitationId,
                Title = source.Title,
                Position = position
            }));
        transaction.Context.SaveChanges();
    }

    private void QueueIndexingJob(
        Guid id,
        int revision,
        StoredKnowledgeDocument document,
        DateTimeOffset now)
    {
        var context = transaction.Context;
        var documentId = id.ToString("D");
        context.KnowledgeIndexingJobs
            .Where(job => job.DocumentId == documentId
                && (job.State == "pending" || job.State == "processing"))
            .ExecuteUpdate(update => update
                .SetProperty(job => job.State, "stale")
                .SetProperty(job => job.CompletedAt, Format(now)));
        if (!RequiresEmbedding(document))
            return;
        context.KnowledgeIndexingJobs.Add(new KnowledgeIndexingJobModel
        {
            Id = GuidFactory.New().ToString("D"),
            DocumentId = documentId,
            Revision = revision,
            ContentHash = document.ContentHash,
            State = "pending",
            Attempts = 0,
            RequestedAt = Format(now)
        });
        context.SaveChanges();
    }

    private static bool RequiresEmbedding(StoredKnowledgeDocument document) =>
        document.Kind == "Concept";

    private void RefreshFts(Guid idValue, StoredKnowledgeDocument document)
    {
        var context = transaction.Context;
        var id = idValue.ToString("D");
        context.KnowledgeFts
            .Where(row => row.DocumentId == id)
            .ExecuteDelete();
        context.KnowledgeFts.Add(new KnowledgeFtsModel
        {
            DocumentId = id,
            Reference = document.Reference,
            Title = document.Title,
            Description = document.Description,
            Tags = string.Join(' ', document.Tags),
            Content = document.Markdown
        });
        context.SaveChanges();
    }

    private Guid? ReadAliasDocumentId(string reference)
    {
        var value = transaction.Context.KnowledgeAliases.AsNoTracking()
            .Where(alias => alias.OldReference == reference)
            .Select(alias => alias.DocumentId)
            .FirstOrDefault();
        return value is null ? null : Guid.Parse(value);
    }

    private string[] ReadKnownReferences()
    {
        return transaction.Context.KnowledgeDocuments.AsNoTracking().Select(document => document.Reference)
            .Union(transaction.Context.KnowledgeAliases.AsNoTracking().Select(alias => alias.OldReference))
            .ToArray();
    }

    private void ArchiveEdges(string reference, DateTimeOffset changedAt, bool includeIncoming = false)
    {
        var context = transaction.Context;
        var lastRowId = long.MinValue;
        while (true)
        {
            var batch = context.KnowledgeEdges.AsNoTracking()
                .Where(edge => edge.EvidenceReference == reference || edge.FromReference == reference
                    || (includeIncoming && edge.ToReference == reference))
                .Where(edge => EF.Property<long>(edge, "RowId") > lastRowId)
                .OrderBy(edge => EF.Property<long>(edge, "RowId"))
                .Select(edge => new { RowId = EF.Property<long>(edge, "RowId"), Edge = edge })
                .Take(EdgeHistoryArchiveBatchSize)
                .ToArray();
            if (batch.Length == 0)
                return;

            context.KnowledgeEdgeHistory.AddRange(batch.Select(item => ToHistoryModel(item.Edge, changedAt)));
            context.SaveChanges();
            lastRowId = batch[^1].RowId;
        }
    }

    private static KnowledgeEdgeHistoryModel ToHistoryModel(
        KnowledgeEdgeModel edge,
        DateTimeOffset archivedAt) =>
        new()
        {
            EdgeId = edge.Id,
            FromReference = edge.FromReference,
            ToReference = edge.ToReference,
            Relation = edge.Relation,
            Origin = edge.Origin,
            EvidenceReference = edge.EvidenceReference,
            EvidenceRevision = edge.EvidenceRevision,
            EvidenceLocation = edge.EvidenceLocation,
            Context = edge.Context,
            Anchor = edge.Anchor,
            OriginalTarget = edge.OriginalTarget,
            Resolved = edge.Resolved,
            CreatedAt = edge.CreatedAt,
            ArchivedAt = Format(archivedAt)
        };

    private string ReadReference(Guid id)
    {
        var documentId = id.ToString("D");
        return transaction.Context.KnowledgeDocuments.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(document => document.Reference).First();
    }

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    private static string? FormatOrNull(DateTimeOffset? value) => value.HasValue ? Format(value.Value) : null;

    private sealed record StoredKnowledgeDocument(
        string Reference,
        string Kind,
        string Markdown,
        string Title,
        string Description,
        string? ConceptType,
        string Lifecycle,
        string ContentHash,
        string[] Tags,
        KnowledgeSourceLink[] Sources);
}
