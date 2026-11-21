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
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore(
    SqliteTransaction transaction, bool captureWorkspaceEvents = false)
    : IKnowledgeCorpusStore, IKnowledgeIndexingJobStore
{
    private const string PathNeighborCollation = "DOTNET_ORDINAL";
    private const int IndexingRecoveryBatchSize = 64;
    private const int EdgeHistoryArchiveBatchSize = 64;
    private const string AbandonedIndexingError = "Indexing retry limit reached after host interruption.";
    private static readonly JsonSerializerOptions ReviewJsonOptions = new(JsonSerializerDefaults.Web);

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
        if (ReadDocument(document.Reference.ToString()) is not null)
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
        AddChange("created", document.Reference.ToString(), document.Revision, "content", document.CreatedAt);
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

        var current = ReadDocument(document.Id.Value);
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
        var resolved = ReadDocument(nextReference);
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
            AddChange("moved", previousReference, document.Revision, "reference", document.UpdatedAt.Value);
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
        AddChange(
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

        var target = ReadDocument(targetId);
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
        return ToRelationshipReadModel(edge).ToResult();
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

        var target = ReadDocument(targetId);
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
        var document = new KnowledgeDocumentReadModel(
            snapshot.Id,
            snapshot.Reference,
            Enum.Parse<KnowledgeDocumentType>(snapshot.Kind, ignoreCase: true),
            markdown,
            snapshot.Title,
            snapshot.Description,
            snapshot.Tags,
            snapshot.Sources,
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
        string? sourcePath,
        string? tag,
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
        var exactSourcePath = string.IsNullOrWhiteSpace(sourcePath) ? null : sourcePath;
        var exactTag = string.IsNullOrWhiteSpace(tag) ? null : tag;
        var documents = transaction.Context.KnowledgeDocuments.AsNoTracking();
        if (prefix is not null)
            documents = documents.Where(document =>
                document.Reference.Substring(0, SqliteDatabaseFunctions.Length(prefix)) == prefix);
        if (exactSourcePath is not null)
            documents = documents.Where(document =>
                transaction.Context.KnowledgeDocumentSources.AsNoTracking().Any(source =>
                    source.DocumentId == document.Id && source.Resource == exactSourcePath));
        if (exactTag is not null)
            documents = documents.Where(document =>
                transaction.Context.KnowledgeDocumentTags.AsNoTracking().Any(documentTag =>
                    documentTag.DocumentId == document.Id && documentTag.Tag == exactTag));
        var rows = (from document in documents
                    join type in transaction.Context.KnowledgeTypes.AsNoTracking()
                        on document.Id equals type.DocumentId into types
                    from type in types.DefaultIfEmpty()
                    orderby EF.Functions.Collate(document.Reference, "BINARY")
                    select new
                    {
                        document.Id,
                        document.Reference,
                        document.Kind,
                        document.Title,
                        document.Description,
                        Type = type == null ? null : type.Type,
                        document.Lifecycle,
                        document.Revision,
                        document.ContentHash,
                        document.EmbeddingState
                    })
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        var items = rows.Take(pageSize).Select(document => new KnowledgeDocumentSummary(
            Guid.Parse(document.Id),
            document.Reference,
            Enum.Parse<KnowledgeDocumentType>(document.Kind, true),
            document.Title,
            document.Description,
            document.Type,
            Enum.Parse<KnowledgeLifecycle>(document.Lifecycle, true),
            document.Revision,
            document.ContentHash,
            document.EmbeddingState)).ToArray();
        var next = rows.Length > pageSize ? EncodeContinuation(snapshot, offset + items.Length) : null;
        return Task.FromResult(new KnowledgeDocumentPage(items, snapshot, next).ToResult());
    }

    public Task<Result<KnowledgeReviewQueuePage>> ListReviewQueueAsync(
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pageSize is < 1 or > 200)
            return Task.FromResult(Error.Validation("Knowledge review page size must be between 1 and 200.")
                .ToFailureResult<KnowledgeReviewQueuePage>());

        var snapshot = Snapshot();
        var offset = 0;
        var fingerprint = ReviewQueueFingerprint(pageSize);
        if (continuationToken is not null)
        {
            if (!TryDecodeFingerprintContinuation(continuationToken, out var tokenSnapshot, out offset, out var tokenFingerprint)
                || tokenFingerprint != fingerprint)
                return Task.FromResult(Error.Validation("The knowledge review continuation token is invalid.")
                    .ToFailureResult<KnowledgeReviewQueuePage>());
            if (tokenSnapshot != snapshot)
                return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during review queue enumeration.")
                    .ToFailureResult<KnowledgeReviewQueuePage>());
        }

        var context = transaction.Context;
        var latestSequences = context.KnowledgeReviews.AsNoTracking()
            .Where(review => review.ChangeSequence <= snapshot)
            .GroupBy(review => review.DocumentId)
            .Select(group => new
            {
                DocumentId = group.Key,
                ChangeSequence = group.Max(review => review.ChangeSequence)
            });
        var rows = (from document in context.KnowledgeDocuments.AsNoTracking()
                    where document.Kind == KnowledgeDocumentType.Concept.ToString()
                        && document.Owner == "concept"
                    join latest in latestSequences on document.Id equals latest.DocumentId into latestGroup
                    from latest in latestGroup.DefaultIfEmpty()
                    join review in context.KnowledgeReviews.AsNoTracking()
                        on latest.ChangeSequence equals review.ChangeSequence into reviewGroup
                    from review in reviewGroup.DefaultIfEmpty()
                    orderby review == null ? 0
                        : review.ReviewedRevision != document.Revision || review.Outcome == "needsFollowUp" ? 1 : 2,
                        review == null ? null : review.ReviewedAt,
                        EF.Functions.Collate(document.Reference, "BINARY"),
                        EF.Functions.Collate(document.Id, "BINARY")
                    select new
                    {
                        document.Id,
                        document.Reference,
                        document.Title,
                        document.Revision,
                        ReviewId = review == null ? null : review.Id,
                        ReviewedRevision = review == null ? (int?)null : review.ReviewedRevision,
                        ReviewedAt = review == null ? null : review.ReviewedAt,
                        Outcome = review == null ? null : review.Outcome,
                        Summary = review == null ? null : review.Summary,
                        Findings = review == null ? null : review.Findings
                    })
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during review queue enumeration.")
                .ToFailureResult<KnowledgeReviewQueuePage>());

        var items = rows.Take(pageSize).Select(row => new KnowledgeReviewQueueItem(
            Guid.Parse(row.Id),
            row.Reference,
            row.Title,
            row.Revision,
            row.ReviewedRevision,
            row.ReviewedAt is null ? null : DateTimeOffset.Parse(row.ReviewedAt, CultureInfo.InvariantCulture),
            row.Outcome is null ? null : ParseReviewOutcome(row.Outcome),
            row.Summary,
            row.Findings is null ? [] : DeserializeReviewFindings(row.Findings),
            row.ReviewedRevision.HasValue && row.ReviewedRevision.Value != row.Revision)).ToArray();
        var next = rows.Length > pageSize
            ? EncodeFingerprintContinuation(snapshot, offset + items.Length, fingerprint)
            : null;
        return Task.FromResult(new KnowledgeReviewQueuePage(items, snapshot, next).ToResult());
    }

    public Task<Result<KnowledgeReviewRecord>> RecordReviewAsync(
        RecordKnowledgeReviewCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!transaction.IsActive)
            return Task.FromResult(Error.Validation("Knowledge reviews require an active unit of work.")
                .ToFailureResult<KnowledgeReviewRecord>());
        var documentId = command.DocumentId.ToString("D");
        var guardedRows = transaction.Context.KnowledgeDocuments
            .Where(item => item.Id == documentId
                && item.Kind == KnowledgeDocumentType.Concept.ToString()
                && item.Owner == "concept"
                && item.Revision == command.ExpectedRevision)
            .ExecuteUpdate(update => update.SetProperty(item => item.Revision, item => item.Revision));
        if (guardedRows != 1)
        {
            var exists = transaction.Context.KnowledgeDocuments.AsNoTracking()
                .Any(item => item.Id == documentId
                    && item.Kind == KnowledgeDocumentType.Concept.ToString()
                    && item.Owner == "concept");
            if (!exists)
                return Task.FromResult(Error.NotFound("Knowledge concept", command.DocumentId.ToString("D"))
                    .ToFailureResult<KnowledgeReviewRecord>());
            return Task.FromResult(new ConcurrencyError(
                    $"Knowledge document revision {command.ExpectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeReviewRecord>());
        }
        var document = transaction.Context.KnowledgeDocuments.AsNoTracking()
            .FirstOrDefault(item => item.Id == documentId);
        if (document is null)
            return Task.FromResult(Error.NotFound("Knowledge concept", command.DocumentId.ToString("D"))
                .ToFailureResult<KnowledgeReviewRecord>());

        var attribution = command.Context.Attribution!;
        var outcome = FormatReviewOutcome(command.Outcome);
        var changeSequence = AddChange("reviewed", document.Reference, document.Revision, "review", command.Context.Now);
        var review = new KnowledgeReviewModel
        {
            ChangeSequence = changeSequence,
            Id = GuidFactory.New().ToString("D"),
            DocumentId = documentId,
            ReviewedRevision = document.Revision,
            ReviewedAt = Format(command.Context.Now),
            Outcome = outcome,
            Summary = command.Summary,
            Findings = JsonSerializer.Serialize(command.Findings, ReviewJsonOptions),
            AttributionKind = attribution.Kind.ToString().ToLowerInvariant(),
            AttributionLabel = attribution.Label
        };
        transaction.Context.KnowledgeReviews.Add(review);
        transaction.Context.SaveChanges();
        return Task.FromResult(new KnowledgeReviewRecord(
            Guid.Parse(review.Id),
            command.DocumentId,
            document.Reference,
            review.ReviewedRevision,
            command.Context.Now,
            command.Outcome,
            review.Summary,
            command.Findings,
            attribution).ToResult());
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

        var ftsQuery = string.Join(" OR ", terms.Select(term => $"\"{term.Replace("\"", "\"\"")}\""));
        var documents = SearchScope(query);
        IQueryable<KnowledgeDocumentModel> matched;
        IQueryable<KnowledgeDocumentModel> ordered;
        if (query.Mode == KnowledgeSearchMode.Literal)
        {
            matched = documents.Where(document =>
                SqliteDatabaseFunctions.Lower(document.Reference).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Markdown).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Title).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || SqliteDatabaseFunctions.Lower(document.Description).Contains(SqliteDatabaseFunctions.Lower(query.Text))
                || transaction.Context.KnowledgeDocumentTags.Any(tag =>
                    tag.DocumentId == document.Id
                    && SqliteDatabaseFunctions.Lower(tag.Tag).Contains(SqliteDatabaseFunctions.Lower(query.Text))));
            ordered = matched.OrderBy(document => EF.Functions.Collate(document.Reference, "BINARY"));
        }
        else
        {
            var matches = from row in transaction.Context.SearchKnowledgeFts(ftsQuery, "bm25()").AsNoTracking()
                          join document in documents on row.DocumentId equals document.Id
                          select new { Document = document, row.Rank };
            matched = matches.Select(row => row.Document);
            ordered = matches.OrderBy(row => row.Rank)
                .ThenBy(row => EF.Functions.Collate(row.Document.Reference, "BINARY"))
                .Select(row => row.Document);
        }
        var count = matched.Count();
        var candidates = ordered.Skip(offset).Take(query.PageSize).ToArray()
            .Select(document => new SearchCandidate(
                Guid.Parse(document.Id), document.Reference,
                Enum.Parse<KnowledgeDocumentType>(document.Kind, true), document.Markdown,
                Enum.Parse<KnowledgeLifecycle>(document.Lifecycle, true), document.Revision,
                document.Owner, document.Title)).ToArray();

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
                candidate.Title,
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
            transaction.Context.KnowledgeDocuments.Count(),
            transaction.Context.KnowledgeFts.Count(),
            CountCurrentEmbeddings(embeddingModel),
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

        var embeddings = transaction.Context.KnowledgeEmbeddings.AsNoTracking()
            .Where(embedding => embedding.Model == embeddingModel);
        var candidateRows = from document in SearchScope(query)
                            join embedding in embeddings
                                on new { document.Id, document.Revision, document.ContentHash }
                                equals new { Id = embedding.DocumentId, embedding.Revision, embedding.ContentHash }
                                into matchingEmbeddings
                            from embedding in matchingEmbeddings.DefaultIfEmpty()
                            select new
                            {
                                document.Id, document.Reference, document.Kind, document.Markdown,
                                document.Lifecycle, document.Revision, document.Owner, document.Title,
                                Vector = embedding == null ? null : embedding.Vector,
                                Dimensions = embedding == null ? (int?)null : embedding.Dimensions
                            };
        var candidates = new Dictionary<Guid, VectorCandidate>();
        var semanticRanks = new Dictionary<Guid, (int Rank, double Similarity)>();
        var dimensionMismatches = 0;
        foreach (var row in candidateRows)
        {
            var id = Guid.Parse(row.Id);
            var candidate = new VectorCandidate(
                id, row.Reference, Enum.Parse<KnowledgeDocumentType>(row.Kind, true), row.Markdown,
                Enum.Parse<KnowledgeLifecycle>(row.Lifecycle, true), row.Revision, row.Owner,
                row.Title, row.Vector, row.Dimensions);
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
            var keywordRows = from row in transaction.Context.SearchKnowledgeFts(ftsQuery, "bm25()").AsNoTracking()
                              join document in SearchScope(query) on row.DocumentId equals document.Id
                              orderby row.Rank, EF.Functions.Collate(document.Reference, "BINARY")
                              select document.Id;
            var rank = 0;
            foreach (var documentId in keywordRows)
            {
                var id = Guid.Parse(documentId);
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
                candidate.Title,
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
            transaction.Context.KnowledgeDocuments.Count(),
            transaction.Context.KnowledgeFts.Count(),
            CountCurrentEmbeddings(embeddingModel),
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

        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == query.Reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == query.Reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == query.Reference || edge.ToReference == query.Reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);

        var rows = edges
            .OrderBy(edge => EF.Functions.Collate(edge.FromReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.ToReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize).Select(ToRelationshipReadModel).ToArray();
        return Task.FromResult(new KnowledgeRelationshipPage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Length) : null).ToResult());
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

        IQueryable<KnowledgeEdgeHistoryModel> edges = transaction.Context.KnowledgeEdgeHistory.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == query.Reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == query.Reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == query.Reference || edge.ToReference == query.Reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);
        var rows = edges.OrderByDescending(edge => edge.HistoryId)
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize)
            .Select(edge => new KnowledgeRelationshipHistoryReadModel(
                ToRelationshipReadModel(edge),
                DateTimeOffset.Parse(edge.ArchivedAt, CultureInfo.InvariantCulture)))
            .ToArray();
        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during relationship history enumeration.")
                .ToFailureResult<KnowledgeRelationshipHistoryPage>());

        return Task.FromResult(new KnowledgeRelationshipHistoryPage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeFingerprintContinuation(snapshot, offset + items.Length, fingerprint) : null).ToResult());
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
        var directSourcePath = query.SourceReference["source:".Length..];
        var directRows = (
            from source in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
            join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on source.DocumentId equals document.Id
            where source.Resource == directSourcePath && document.Kind == "Concept"
            orderby EF.Functions.Collate(document.Reference, "BINARY")
            select new
            {
                document.Reference,
                document.Revision,
                source.Resource,
                source.CitationId,
                source.Title
            })
            .Take(maxResults + 1)
            .ToArray();
        var directEvidence = directRows.Take(maxResults)
            .Select(item => new KnowledgeSourceImpactEvidence(
                item.Reference,
                item.Revision,
                new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title)))
            .ToArray();
        if (directRows.Length > maxResults)
            complete = false;

        var visited = directEvidence.Select(item => item.Reference).ToHashSet(StringComparer.Ordinal);
        var frontier = directEvidence
            .Select(item => item.Reference)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(reference => reference, StringComparer.Ordinal)
            .ToDictionary(reference => reference, _ => Array.Empty<KnowledgeRelationshipReadModel>(),
                StringComparer.Ordinal);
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
                        || edge.Relation == "derived_from"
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
        var revisionAttributions = new Dictionary<int, string?>();
        var attributions = transaction.Context.AuditEntries.AsNoTracking()
            .Where(entry => entry.AggregateType == "KnowledgeDocument" && entry.AggregateId == documentId)
            .OrderBy(entry => entry.Sequence)
            .Select(entry => new { entry.AggregateVersion, entry.Attribution });
        foreach (var attribution in attributions)
            revisionAttributions[attribution.AggregateVersion] = attribution.Attribution;

        var rows = transaction.Context.KnowledgeRevisions.AsNoTracking()
            .Where(revision => revision.DocumentId == documentId)
            .OrderByDescending(revision => revision.Revision)
            .Select(revision => new
            {
                revision.Revision, revision.Reference, revision.ContentHash,
                revision.Actor, revision.ChangedAt, revision.Operation
            }).ToArray();
        var revisions = rows.Select(revision => new KnowledgeRevisionReadModel(
            revision.Revision,
            revision.Reference,
            revision.ContentHash,
            revision.Actor,
            DateTimeOffset.Parse(revision.ChangedAt, CultureInfo.InvariantCulture),
            revision.Operation,
            ReadRevisionAttribution(revisionAttributions.GetValueOrDefault(revision.Revision)))).ToArray();
        return Task.FromResult(new KnowledgeRevisionPage(revisions).ToResult());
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

        ((SqliteConnection)transaction.Context.Database.GetDbConnection())
            .CreateCollation(PathNeighborCollation, StringComparer.Ordinal.Compare);
        var snapshot = Snapshot();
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
            if (depth >= query.MaxDepth)
            {
                foreach (var (reference, _) in ReadPathNeighbors(current, query, cancellationToken))
                {
                    if (!visited.Contains(reference))
                    {
                        reachedDepthLimit = true;
                        break;
                    }
                }
                continue;
            }

            foreach (var (next, edge) in ReadPathNeighbors(current, query, cancellationToken))
            {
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

        if (Snapshot() != snapshot)
            return Task.FromResult(new ConcurrencyError("The knowledge corpus changed during path enumeration.")
                .ToFailureResult<KnowledgePathResponse>());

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
            snapshot,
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

        var rows = (
            from source in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
            join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on source.DocumentId equals document.Id
            join sharedSource in transaction.Context.KnowledgeDocumentSources.AsNoTracking()
                on source.Resource equals sharedSource.Resource
            join relatedDocument in transaction.Context.KnowledgeDocuments.AsNoTracking()
                on sharedSource.DocumentId equals relatedDocument.Id
            where document.Reference == query.Reference && relatedDocument.Id != document.Id
            select new
            {
                SourceResource = source.Resource,
                RelatedReference = relatedDocument.Reference,
                EvidenceReference = relatedDocument.Reference,
                EvidenceRevision = relatedDocument.Revision,
                sharedSource.CitationId,
                sharedSource.Title
            })
            .Distinct()
            .OrderBy(item => EF.Functions.Collate(item.SourceResource, "BINARY"))
            .ThenBy(item => EF.Functions.Collate(item.RelatedReference, "BINARY"))
            .ThenBy(item => EF.Functions.Collate(item.EvidenceReference, "BINARY"))
            .Skip(offset)
            .Take(query.PageSize + 1)
            .ToArray();
        var hasMore = rows.Length > query.PageSize;
        var items = rows.Take(query.PageSize)
            .Select(item => new KnowledgeSharedSourceReadModel(
                $"source:{item.SourceResource}",
                item.RelatedReference,
                item.EvidenceReference,
                item.EvidenceRevision,
                "",
                item.CitationId,
                item.Title))
            .ToArray();
        return Task.FromResult(new KnowledgeSharedSourcePage(
            items,
            snapshot,
            !hasMore,
            hasMore ? EncodeContinuation(snapshot, offset + items.Length) : null).ToResult());
    }

    public Task<Result<KnowledgeIndexingJob?>> ClaimNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot be claimed inside a knowledge write.")
                .ToFailureResult<KnowledgeIndexingJob?>());

        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var claimTime = Format(DateTimeOffset.UtcNow);
        var abandonedJobs = context.KnowledgeIndexingJobs.AsNoTracking()
            .Where(job => job.State == "processing" && job.Attempts >= 3
                && job.StartedAt != null
                && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                    < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes"))
            .OrderBy(job => job.RequestedAt)
            .ThenBy(job => job.Id)
            .Select(job => new { job.Id, job.DocumentId })
            .Take(IndexingRecoveryBatchSize)
            .ToArray();
        var abandonedIds = abandonedJobs.Select(job => job.Id).ToArray();
        var abandonedDocumentIds = abandonedJobs
            .Select(job => job.DocumentId)
            .Distinct()
            .ToArray();
        if (abandonedIds.Length > 0)
        {
            context.KnowledgeDocuments
                .Where(document => abandonedDocumentIds.Contains(document.Id)
                    && context.KnowledgeIndexingJobs.Any(job =>
                        abandonedIds.Contains(job.Id)
                        && job.DocumentId == document.Id
                        && job.Revision == document.Revision
                        && job.ContentHash == document.ContentHash))
                .ExecuteUpdate(update => update.SetProperty(document => document.EmbeddingState, "failed"));

            context.KnowledgeIndexingJobs
                .Where(job => abandonedIds.Contains(job.Id))
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "failed")
                    .SetProperty(job => job.Error, AbandonedIndexingError)
                    .SetProperty(job => job.CompletedAt, claimTime));

            var changes = (
                from job in context.KnowledgeIndexingJobs.AsNoTracking()
                join document in context.KnowledgeDocuments.AsNoTracking()
                    on new { job.DocumentId, job.Revision }
                    equals new { DocumentId = document.Id, document.Revision }
                where abandonedIds.Contains(job.Id)
                select new KnowledgeChangeModel
                {
                    Operation = "index_failed",
                    Reference = document.Reference,
                    Revision = document.Revision,
                    ChangeKind = "indexing",
                    ChangedAt = claimTime
                })
                .ToArray();
            context.KnowledgeChanges.AddRange(changes);
            context.SaveChanges();
        }

        var candidateId = context.KnowledgeIndexingJobs
            .Where(job => (job.State == "pending" && job.Attempts < 3)
                || (job.State == "processing" && job.Attempts < 3
                    && job.StartedAt != null
                    && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                        < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes")))
            .OrderBy(job => job.RequestedAt)
            .ThenBy(job => job.Id)
            .Select(job => job.Id)
            .FirstOrDefault();
        if (candidateId is null)
        {
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var startedAt = Format(DateTimeOffset.UtcNow);
        var claimedCount = context.KnowledgeIndexingJobs
            .Where(job => job.Id == candidateId
                && ((job.State == "pending" && job.Attempts < 3)
                    || (job.State == "processing" && job.Attempts < 3
                        && job.StartedAt != null
                        && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                            < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes"))))
            .ExecuteUpdate(update => update
                .SetProperty(job => job.State, "processing")
                .SetProperty(job => job.Attempts, job => job.Attempts + 1)
                .SetProperty(job => job.Error, (string?)null)
                .SetProperty(job => job.StartedAt, startedAt));
        if (claimedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var claimed = context.KnowledgeIndexingJobs.AsNoTracking()
            .Where(job => job.Id == candidateId)
            .Select(job => new
            {
                job.Id,
                job.DocumentId,
                job.Revision,
                job.Attempts,
                job.ContentHash
            })
            .Single();
        var documentContent = context.KnowledgeDocuments.AsNoTracking()
            .Where(document => document.Id == claimed.DocumentId
                && document.Revision == claimed.Revision
                && document.ContentHash == claimed.ContentHash)
            .Select(document => document.Markdown)
            .SingleOrDefault();
        if (documentContent is null)
        {
            context.KnowledgeIndexingJobs
                .Where(job => job.Id == claimed.Id && job.State == "processing"
                    && job.Attempts == claimed.Attempts)
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "stale")
                    .SetProperty(job => job.CompletedAt, Format(DateTimeOffset.UtcNow)));
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(document => document.Id == claimed.DocumentId
                && document.Revision == claimed.Revision
                && document.ContentHash == claimed.ContentHash)
            .ExecuteUpdate(update => update.SetProperty(document => document.EmbeddingState, "processing"));
        if (updatedDocumentCount != 1)
        {
            context.KnowledgeIndexingJobs
                .Where(job => job.Id == claimed.Id && job.State == "processing"
                    && job.Attempts == claimed.Attempts)
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "stale")
                    .SetProperty(job => job.CompletedAt, Format(DateTimeOffset.UtcNow)));
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        databaseTransaction.Commit();
        return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(new KnowledgeIndexingJob(
            Guid.Parse(claimed.Id),
            Guid.Parse(claimed.DocumentId),
            claimed.Revision,
            claimed.Attempts,
            claimed.ContentHash,
            documentContent)));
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
        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var documentId = job.DocumentId.ToString("D");
        var document = context.KnowledgeDocuments.AsNoTracking()
            .SingleOrDefault(item => item.Id == documentId
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash);
        var isCurrentAttempt = context.KnowledgeIndexingJobs.AsNoTracking()
            .Any(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt);
        if (document is null || !isCurrentAttempt)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }

        var embedding = context.KnowledgeEmbeddings.Find(documentId, job.Revision, model);
        if (embedding is null)
        {
            embedding = new KnowledgeEmbeddingModel
            {
                DocumentId = documentId,
                Revision = job.Revision,
                Model = model,
                Dimensions = vector.Length,
                Vector = bytes,
                ContentHash = job.ContentHash,
                CreatedAt = Format(DateTimeOffset.UtcNow)
            };
            context.KnowledgeEmbeddings.Add(embedding);
        }
        else
        {
            embedding.Dimensions = vector.Length;
            embedding.Vector = bytes;
            embedding.ContentHash = job.ContentHash;
            embedding.CreatedAt = Format(DateTimeOffset.UtcNow);
        }

        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(item => item.Id == documentId
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash
                && context.KnowledgeIndexingJobs.Any(indexingJob =>
                    indexingJob.Id == job.Id.ToString("D")
                    && indexingJob.State == "processing"
                    && indexingJob.Attempts == job.Attempt))
            .ExecuteUpdate(update => update.SetProperty(item => item.EmbeddingState, "ready"));
        if (updatedDocumentCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge document changed during indexing.")
                .ToFailureResult<Unit>());
        }

        var completedAt = Format(DateTimeOffset.UtcNow);
        var completedCount = context.KnowledgeIndexingJobs
            .Where(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.State, "completed")
                .SetProperty(item => item.CompletedAt, completedAt));
        if (completedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }

        SetCorpusMeta(context, "embedding_model", model);
        SetCorpusMeta(
            context,
            "embedding_dimensions",
            vector.Length.ToString(CultureInfo.InvariantCulture));
        context.KnowledgeChanges.Add(new KnowledgeChangeModel
        {
            Operation = "indexed",
            Reference = document.Reference,
            Revision = document.Revision,
            ChangeKind = "indexing",
            ChangedAt = Format(DateTimeOffset.UtcNow)
        });
        context.SaveChanges();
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
        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var at = Format(DateTimeOffset.UtcNow);
        var failedCount = context.KnowledgeIndexingJobs
            .Where(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.State, job.Attempt >= 3 ? "failed" : "pending")
                .SetProperty(
                    item => item.Error,
                    string.IsNullOrWhiteSpace(error) ? "Embedding failed." : error)
                .SetProperty(item => item.CompletedAt, at));
        if (failedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }
        var document = context.KnowledgeDocuments.AsNoTracking()
            .Where(item =>
                item.Id == job.DocumentId.ToString("D")
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash)
            .Select(item => new { item.Reference, item.Revision })
            .SingleOrDefault();
        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(item =>
                item.Id == job.DocumentId.ToString("D")
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.EmbeddingState, job.Attempt >= 3 ? "failed" : "pending"));
        if (updatedDocumentCount == 1 && document is not null)
        {
            context.KnowledgeChanges.Add(new KnowledgeChangeModel
            {
                Operation = job.Attempt >= 3 ? "index_failed" : "index_retry",
                Reference = document.Reference,
                Revision = document.Revision,
                ChangeKind = "indexing",
                ChangedAt = at
            });
            context.SaveChanges();
        }
        databaseTransaction.Commit();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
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

    private long AddChange(string operation, string reference, int? revision, string kind, DateTimeOffset now)
    {
        var change = new KnowledgeChangeModel
        {
            Operation = operation,
            Reference = reference,
            Revision = revision,
            ChangeKind = kind,
            ChangedAt = Format(now)
        };
        transaction.Context.KnowledgeChanges.Add(change);
        transaction.Context.SaveChanges();
        return change.Sequence;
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

    private IQueryable<KnowledgeDocumentModel> SearchScope(SearchKnowledgeQuery query)
    {
        var documents = transaction.Context.KnowledgeDocuments.AsNoTracking();
        if (query.PathPrefix is { } prefix)
            documents = documents.Where(document =>
                document.Reference.Substring(0, SqliteDatabaseFunctions.Length(prefix)) == prefix);
        if (query.ConceptType is { } conceptType)
            documents = documents.Where(document => transaction.Context.KnowledgeTypes
                .Any(type => type.DocumentId == document.Id && type.Type == conceptType));
        if (query.Lifecycle is { } lifecycle)
        {
            var value = lifecycle.ToString();
            documents = documents.Where(document => document.Lifecycle == value);
        }
        return documents;
    }

    private int CountCurrentEmbeddings(string? model)
    {
        var embeddings = transaction.Context.KnowledgeEmbeddings.AsNoTracking();
        if (model is not null)
            embeddings = embeddings.Where(embedding => embedding.Model == model);
        return (from embedding in embeddings
                join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                    on new { embedding.DocumentId, embedding.Revision, embedding.ContentHash }
                    equals new { DocumentId = document.Id, document.Revision, document.ContentHash }
                select embedding).Count();
    }

    private string[] ReadSources(string reference) =>
        transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.FromReference == reference && edge.Relation == "derived_from")
            .Select(edge => edge.ToReference).Distinct()
            .OrderBy(value => EF.Functions.Collate(value, "BINARY")).ToArray();

    private string? ReadSourceState(Guid documentId)
    {
        var id = documentId.ToString("D");
        return transaction.Context.KnowledgeSourceDocuments.AsNoTracking()
            .Where(source => source.DocumentId == id)
            .Select(source => source.State)
            .FirstOrDefault();
    }

    private string[] ReadSearchWarnings()
    {
        var warnings = new List<string>();
        var jobs = transaction.Context.KnowledgeIndexingJobs.AsNoTracking();
        var pending = jobs.Count(job => job.State == "pending");
        if (pending > 0)
            warnings.Add($"pending_embeddings:{pending}");
        var processing = jobs.Count(job => job.State == "processing");
        if (processing > 0)
            warnings.Add($"processing_embeddings:{processing}");
        var failed = jobs.Count(job => job.State == "failed");
        if (failed > 0)
            warnings.Add($"failed_embeddings:{failed}");
        var unavailableSources = transaction.Context.KnowledgeSourceDocuments.Count(source => source.State != "current");
        if (unavailableSources > 0)
            warnings.Add($"unavailable_sources:{unavailableSources}");
        return warnings.ToArray();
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

    private StoredDocument? ReadDocument(string reference)
    {
        var document = (from item in transaction.Context.KnowledgeDocuments.AsNoTracking()
                        join alias in transaction.Context.KnowledgeAliases.AsNoTracking()
                            on item.Id equals alias.DocumentId into aliases
                        from alias in aliases.DefaultIfEmpty()
                        where item.Reference == reference || alias!.OldReference == reference
                        select item).FirstOrDefault();
        return document is null ? null : ToStoredDocument(document);
    }

    private StoredDocument? ReadDocument(Guid id)
    {
        var documentId = id.ToString("D");
        var document = transaction.Context.KnowledgeDocuments.AsNoTracking()
            .FirstOrDefault(item => item.Id == documentId);
        return document is null ? null : ToStoredDocument(document);
    }

    private Guid? ReadAliasDocumentId(string reference)
    {
        var value = transaction.Context.KnowledgeAliases.AsNoTracking()
            .Where(alias => alias.OldReference == reference)
            .Select(alias => alias.DocumentId)
            .FirstOrDefault();
        return value is null ? null : Guid.Parse(value);
    }

    private List<KnowledgeRelationshipReadModel> ReadEdgesToTarget(
        string targetReference,
        string? relation,
        int limit)
    {
        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.ToReference == targetReference);
        if (relation is not null)
            edges = edges.Where(edge => edge.Relation == relation);
        return edges
            .OrderBy(edge => EF.Functions.Collate(edge.FromReference, "BINARY"))
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Take(limit)
            .ToArray()
            .Select(ToRelationshipReadModel)
            .ToList();
    }

    private IEnumerable<(string Reference, KnowledgeRelationshipReadModel Edge)> ReadPathNeighbors(
        string reference,
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken)
    {
        const int batchSize = 500;
        var offset = 0;
        string? currentReference = null;
        KnowledgeRelationshipReadModel? selectedEdge = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edges = ReadPathEdgeBatch(reference, query, offset, batchSize);
            offset += edges.Length;
            foreach (var edge in edges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var neighbor = Neighbor(edge, reference, query.Direction);
                if (neighbor is null)
                    continue;
                if (currentReference is not null
                    && !string.Equals(currentReference, neighbor, StringComparison.Ordinal))
                {
                    yield return (currentReference, selectedEdge!);
                    currentReference = neighbor;
                    selectedEdge = edge;
                }
                else if (currentReference is null)
                {
                    currentReference = neighbor;
                    selectedEdge = edge;
                }
                else if (edge.Id.CompareTo(selectedEdge!.Id) < 0)
                    selectedEdge = edge;
            }

            if (edges.Length < batchSize)
                break;
        }

        if (currentReference is not null)
            yield return (currentReference, selectedEdge!);
    }

    private KnowledgeRelationshipReadModel[] ReadPathEdgeBatch(
        string reference,
        GetKnowledgePathQuery query,
        int offset,
        int batchSize)
    {
        IQueryable<KnowledgeEdgeModel> edges = transaction.Context.KnowledgeEdges.AsNoTracking();
        edges = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges.Where(edge => edge.FromReference == reference),
            KnowledgeRelationshipDirection.Incoming => edges.Where(edge => edge.ToReference == reference),
            KnowledgeRelationshipDirection.Both => edges.Where(edge =>
                edge.FromReference == reference || edge.ToReference == reference),
            _ => edges
        };
        if (query.Relation is not null)
            edges = edges.Where(edge => edge.Relation == query.Relation);

        var ordered = query.Direction switch
        {
            KnowledgeRelationshipDirection.Outgoing => edges
                .OrderBy(edge => EF.Functions.Collate(edge.ToReference, PathNeighborCollation)),
            KnowledgeRelationshipDirection.Incoming => edges
                .OrderBy(edge => EF.Functions.Collate(edge.FromReference, PathNeighborCollation)),
            KnowledgeRelationshipDirection.Both => edges.OrderBy(edge => EF.Functions.Collate(
                edge.FromReference == reference ? edge.ToReference : edge.FromReference,
                PathNeighborCollation)),
            _ => edges.OrderBy(edge => EF.Functions.Collate(edge.ToReference, PathNeighborCollation))
        };
        return ordered
            .ThenBy(edge => EF.Functions.Collate(edge.Id, "BINARY"))
            .Skip(offset)
            .Take(batchSize)
            .ToArray()
            .Select(ToRelationshipReadModel)
            .ToArray();
    }

    private static KnowledgeRelationshipReadModel ToRelationshipReadModel(KnowledgeEdgeModel edge) =>
        new(
            Guid.Parse(edge.Id),
            edge.FromReference,
            edge.ToReference,
            edge.Relation,
            edge.Origin,
            edge.EvidenceReference,
            edge.EvidenceRevision,
            edge.EvidenceLocation,
            edge.Context,
            edge.Anchor,
            edge.OriginalTarget,
            edge.Resolved);

    private static KnowledgeRelationshipReadModel ToRelationshipReadModel(KnowledgeEdgeHistoryModel edge) =>
        new(
            Guid.Parse(edge.EdgeId),
            edge.FromReference,
            edge.ToReference,
            edge.Relation,
            edge.Origin,
            edge.EvidenceReference,
            edge.EvidenceRevision,
            edge.EvidenceLocation,
            edge.Context,
            edge.Anchor,
            edge.OriginalTarget,
            edge.Resolved);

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

    private StoredDocument? ReadRevision(Guid id, int revision)
    {
        var documentId = id.ToString("D");
        var row = (from item in transaction.Context.KnowledgeRevisions.AsNoTracking()
                   join document in transaction.Context.KnowledgeDocuments.AsNoTracking()
                       on item.DocumentId equals document.Id
                   where item.DocumentId == documentId && item.Revision == revision
                   select new { Item = item, Document = document }).FirstOrDefault();
        if (row is null)
            return null;
        var tags = transaction.Context.KnowledgeRevisionTags.AsNoTracking()
            .Where(item => item.DocumentId == documentId && item.Revision == revision)
            .OrderBy(item => item.Position)
            .Select(item => item.Tag)
            .ToArray();
        var sources = transaction.Context.KnowledgeRevisionSources.AsNoTracking()
            .Where(item => item.DocumentId == documentId && item.Revision == revision)
            .OrderBy(item => item.Position)
            .Select(item => new { item.Resource, item.CitationId, item.Title })
            .ToArray()
            .Select(item => new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title))
            .ToArray();
        return new StoredDocument(
            Guid.Parse(row.Document.Id),
            row.Item.Reference,
            row.Document.Kind,
            row.Item.Markdown,
            row.Item.Title,
            row.Item.Description,
            tags,
            sources,
            row.Item.Type,
            row.Item.Lifecycle,
            row.Item.Revision,
            row.Item.ContentHash,
            DateTimeOffset.Parse(row.Document.CreatedAt, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.Item.ChangedAt, CultureInfo.InvariantCulture),
            row.Document.EmbeddingState);
    }

    private StoredDocument ToStoredDocument(KnowledgeDocumentModel document)
    {
        var documentId = document.Id;
        var tags = transaction.Context.KnowledgeDocumentTags.AsNoTracking()
            .Where(item => item.DocumentId == documentId)
            .OrderBy(item => item.Position)
            .Select(item => item.Tag)
            .ToArray();
        var sources = transaction.Context.KnowledgeDocumentSources.AsNoTracking()
            .Where(item => item.DocumentId == documentId)
            .OrderBy(item => item.Position)
            .Select(item => new { item.Resource, item.CitationId, item.Title })
            .ToArray()
            .Select(item => new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title))
            .ToArray();
        var type = transaction.Context.KnowledgeTypes.AsNoTracking()
            .Where(item => item.DocumentId == documentId)
            .Select(item => item.Type)
            .FirstOrDefault();
        return new StoredDocument(
            Guid.Parse(documentId),
            document.Reference,
            document.Kind,
            document.Markdown,
            document.Title,
            document.Description,
            tags,
            sources,
            type,
            document.Lifecycle,
            document.Revision,
            document.ContentHash,
            DateTimeOffset.Parse(document.CreatedAt, CultureInfo.InvariantCulture),
            document.UpdatedAt is null
                ? null
                : DateTimeOffset.Parse(document.UpdatedAt, CultureInfo.InvariantCulture),
            document.EmbeddingState);
    }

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
        var documentId = id.ToString("D");
        return transaction.Context.KnowledgeDocuments.AsNoTracking()
            .Where(document => document.Id == documentId)
            .Select(document => document.Reference).First();
    }

    private long Snapshot() => KnowledgeChangeSnapshots.ReadBrowse(transaction.Context);

    private static void SetCorpusMeta(SqlitePersistenceContext context, string key, string value)
    {
        var metadata = context.KnowledgeCorpusMetadata.Find(key);
        if (metadata is null)
            context.KnowledgeCorpusMetadata.Add(new KnowledgeCorpusMetaModel { Key = key, Value = value });
        else
            metadata.Value = value;
    }

    private static string EncodeContinuation(long snapshot, int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}"));

    private static string EncodeDocumentContinuation(Guid documentId, int revision, int nextLine) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{documentId:N}:{revision}:{nextLine}"));

    private static string EncodeFingerprintContinuation(long snapshot, int offset, string fingerprint) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshot}:{offset}:{fingerprint}"));

    private static string ReviewQueueFingerprint(int pageSize) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"knowledge-review-queue:v1:{pageSize}")));

    private static string FormatReviewOutcome(KnowledgeReviewOutcome outcome) => outcome switch
    {
        KnowledgeReviewOutcome.Accurate => "accurate",
        KnowledgeReviewOutcome.Updated => "updated",
        KnowledgeReviewOutcome.NeedsFollowUp => "needsFollowUp",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    private static KnowledgeReviewOutcome ParseReviewOutcome(string outcome) => outcome switch
    {
        "accurate" => KnowledgeReviewOutcome.Accurate,
        "updated" => KnowledgeReviewOutcome.Updated,
        "needsFollowUp" => KnowledgeReviewOutcome.NeedsFollowUp,
        _ => throw new InvalidOperationException($"Unknown knowledge review outcome: {outcome}.")
    };

    private static KnowledgeReviewFinding[] DeserializeReviewFindings(string findings) =>
        JsonSerializer.Deserialize<KnowledgeReviewFinding[]>(findings, ReviewJsonOptions) ?? [];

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

    private sealed class IndexingTrackingScope : IDisposable
    {
        private readonly SqlitePersistenceContext _context;

        public IndexingTrackingScope(SqlitePersistenceContext context)
        {
            _context = context;
            Clear();
        }

        public void Dispose() => Clear();

        private void Clear()
        {
            foreach (var entry in _context.ChangeTracker.Entries()
                .Where(entry => entry.Entity is KnowledgeIndexingJobModel
                    or KnowledgeEmbeddingModel
                    or KnowledgeDocumentModel
                    or KnowledgeCorpusMetaModel
                    or KnowledgeChangeModel)
                .ToArray())
                entry.State = EntityState.Detached;
        }
    }

    private sealed record SearchCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string Title);

    private sealed record VectorCandidate(
        Guid Id,
        string Reference,
        KnowledgeDocumentType Kind,
        string Markdown,
        KnowledgeLifecycle Lifecycle,
        int Revision,
        string Owner,
        string Title,
        byte[]? Vector,
        int? Dimensions);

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

    private sealed record StoredDocument(
        Guid Id,
        string Reference,
        string Kind,
        string Markdown,
        string Title,
        string Description,
        string[] Tags,
        KnowledgeSourceLink[] Sources,
        string? ConceptType,
        string Lifecycle,
        int Revision,
        string ContentHash,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        string IndexingState);
}
