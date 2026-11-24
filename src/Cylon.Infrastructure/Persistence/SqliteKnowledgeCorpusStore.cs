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
using Xin.Libs.Results;
using static Cylon.Domain.Knowledge.KnowledgeDocumentOperations;
using static Cylon.Infrastructure.Persistence.SqliteKnowledgeDocumentRows;
using static Cylon.Infrastructure.Persistence.SqliteKnowledgeProjectionWriter;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeCorpusStore(
    SqliteTransaction transaction, bool captureWorkspaceEvents = false)
    : IKnowledgeCorpusStore
{
    private readonly SqliteKnowledgeDocumentRows rows = new(transaction);
    private readonly SqliteKnowledgeProjectionWriter projections = new(transaction);
    private readonly SqliteKnowledgeEventWriter events = new(transaction);

    public Task<Result<KnowledgeDocument?>> LoadAsync(
        KnowledgeDocumentId documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (documentId.Value == Guid.Empty)
            return Task.FromResult(Error.Validation("A knowledge document ID is required.")
                .ToFailureResult<KnowledgeDocument?>());

        var stored = SqliteKnowledgeRows.ReadDocument(transaction.Context, documentId.Value);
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

    public Task<Result<KnowledgeDocumentWriteResponse>> AddAsync(
        KnowledgeDocument document,
        string actor,
        IReadOnlyList<RelationshipChange> relationships,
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
        if (document.Revision != 1 || document.PendingRelationshipChange is not null)
            return Task.FromResult(Error.Validation("A knowledge concept must start at revision one.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (relationships.Any(change => change.SourceId != document.Id || change.ExpectedRevision != 0)
            || relationships.Select(change => (change.TargetId, change.Relation)).Distinct().Count() != relationships.Count)
            return Task.FromResult(Error.Validation("Knowledge relationships require existing target IDs, nonempty relations, and unique target-relation pairs.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var targetIds = relationships.Select(relationship => relationship.TargetId.Value.ToString("D"))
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
            rows.InsertDocument(
                document.Id.Value,
                storedDocument,
                document.Revision,
                document.CreatedAt,
                document.UpdatedAt,
                RequiresEmbedding(storedDocument) ? "pending" : "not_applicable");
            rows.ReplaceCurrentFields(document.Id.Value, storedDocument);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return Task.FromResult(new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{document.Reference}'.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        }
        rows.InsertRevision(
            document.Id.Value,
            storedDocument,
            document.Revision,
            actor,
            document.CreatedAt,
            "created");
        SqliteKnowledgeRows.AddChange(
            transaction.Context, "created", document.Reference.ToString(), document.Revision, "content", document.CreatedAt);
        projections.RefreshDocument(document.Id.Value, document.Revision, storedDocument, document.CreatedAt);
        if (relationships.Count > 0)
            projections.AddInitialEdges(
                storedDocument.Reference,
                relationships.Select(change => (targetReferences[change.TargetId.Value.ToString("D")], change.Relation)),
                document.Revision,
                document.CreatedAt);
        projections.ResolveIncomingEdges(storedDocument.Reference);
        if (captureWorkspaceEvents)
            events.CaptureEvent(document.Id.Value, creating: true);
        return Task.FromResult(ToWriteResponse(document, storedDocument.ContentHash).ToResult());
    }

    public Task<Result<KnowledgeDocumentSaveResult>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string actor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Save(document, expectedRevision, actor));
    }

    private Result<KnowledgeDocumentSaveResult> Save(
        KnowledgeDocument document, int expectedRevision, string actor)
    {
        var error = ValidateMutation(document, actor);
        if (error is not null)
            return error.ToFailureResult<KnowledgeDocumentSaveResult>();
        if (!transaction.IsActive)
            return Error.Validation("Knowledge writes require an active unit of work.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        if (document.Kind != KnowledgeDocumentKind.Concept)
            return Error.Validation("Only knowledge concepts can be changed through this operation.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();

        var current = SqliteKnowledgeRows.ReadDocument(transaction.Context, document.Id.Value);
        if (current is null)
            return Error.NotFound("Knowledge document", document.Id.Value.ToString("D"))
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        if (captureWorkspaceEvents && events.EventParents(document.Id.Value).Length > 1)
            return new BusinessRuleViolationError("Resolve the knowledge document fork before changing it.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        if (current.Revision != expectedRevision)
            return new ConcurrencyError(
                    $"Expected knowledge document revision {expectedRevision}, but current revision is {current.Revision}.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        var relationship = document.PendingRelationshipChange;
        if (document.Revision == expectedRevision && relationship is null)
            return new KnowledgeDocumentSaveResult(ToWriteResponse(document, current.ContentHash), null).ToResult();
        if (document.Revision != expectedRevision + 1)
            return Error.Validation("A knowledge write must increase the revision by one.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        var previousReference = current.Reference;
        var nextReference = document.Reference.ToString();
        var moved = !string.Equals(previousReference, nextReference, StringComparison.Ordinal);
        var operation = moved ? "moved" : "updated";
        RelationshipTarget? relationshipTarget = null;
        if (relationship is not null)
        {
            if (relationship.SourceId != document.Id || relationship.ExpectedRevision != expectedRevision || moved)
                return Error.Validation("A relationship change must belong to the current source revision.")
                    .ToFailureResult<KnowledgeDocumentSaveResult>();
            var target = CheckRelationship(nextReference, relationship);
            if (!target.IsSuccessGetValue(out relationshipTarget))
                return target.Error.ToFailureResult<KnowledgeDocumentSaveResult>();

            operation = relationship.Added ? "relationship_added" : "relationship_removed";
        }
        var resolved = SqliteKnowledgeRows.ReadDocument(transaction.Context, nextReference);
        if (resolved is not null && resolved.Id != document.Id.Value)
            return new BusinessRuleViolationError(
                    $"A knowledge document already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        if (ReadAliasDocumentId(nextReference) is { } aliasDocumentId && aliasDocumentId != document.Id.Value)
            return new BusinessRuleViolationError(
                    $"A knowledge alias already uses reference '{nextReference}'.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();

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
            return new ConcurrencyError(
                    $"Knowledge document revision {expectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();
        }
        if (changedRows != 1)
            return new ConcurrencyError(
                    $"Knowledge document revision {expectedRevision} is no longer current.")
                .ToFailureResult<KnowledgeDocumentSaveResult>();

        rows.ReplaceCurrentFields(document.Id.Value, storedDocument);

        if (moved)
        {
            projections.MoveEdges(previousReference, nextReference, document.Revision, document.UpdatedAt!.Value);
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
            SqliteKnowledgeRows.AddChange(
                transaction.Context, "moved", previousReference, document.Revision, "reference", document.UpdatedAt.Value);
        }
        projections.ResolveIncomingEdges(nextReference);

        rows.InsertRevision(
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
        projections.RefreshDocument(document.Id.Value, document.Revision, storedDocument, document.UpdatedAt.Value);

        KnowledgeRelationshipReadModel? addedRelationship = null;
        if (relationship is not null && relationshipTarget is not null)
        {
            if (relationship.Added)
            {
                var edge = projections.AddAuthoredEdge(nextReference, relationshipTarget.Reference, relationship.Relation,
                    document.Revision, document.UpdatedAt.Value);
                addedRelationship = SqliteKnowledgeRows.ToRelationshipReadModel(edge);
            }
            else if (!projections.RemoveEdge(relationshipTarget.Edge!, document.UpdatedAt.Value))
            {
                return new ConcurrencyError("The knowledge relationship is no longer current.")
                    .ToFailureResult<KnowledgeDocumentSaveResult>();
            }
        }

        if (captureWorkspaceEvents)
            events.CaptureEvent(document.Id.Value);
        return new KnowledgeDocumentSaveResult(ToWriteResponse(document, storedDocument.ContentHash), addedRelationship)
            .ToResult();
    }

    private Result<RelationshipTarget> CheckRelationship(string sourceReference, RelationshipChange relationship)
    {
        var targetId = relationship.TargetId.Value;
        var target = SqliteKnowledgeRows.ReadDocument(transaction.Context, targetId);
        if (target is null || target.Kind != KnowledgeDocumentKind.Concept.ToString())
            return Error.NotFound("Knowledge concept", targetId.ToString("D")).ToFailureResult<RelationshipTarget>();
        if (relationship.TargetReference?.ToString() != target.Reference)
            return new ConcurrencyError("The knowledge relationship target changed reference.")
                .ToFailureResult<RelationshipTarget>();

        var matches = transaction.Context.KnowledgeEdges.AsNoTracking()
            .Where(edge => edge.FromReference == sourceReference
                && edge.ToReference == target.Reference
                && edge.Relation == relationship.Relation)
            .OrderBy(edge => edge.Id)
            .Take(2)
            .ToArray();
        if (relationship.Added)
            return matches.Length == 0
                ? new RelationshipTarget(target.Reference, null).ToResult()
                : new BusinessRuleViolationError("The knowledge relationship already exists.")
                    .ToFailureResult<RelationshipTarget>();
        if (matches.Length == 0)
            return Error.NotFound("Knowledge relationship", $"{sourceReference} -> {target.Reference} ({relationship.Relation})")
                .ToFailureResult<RelationshipTarget>();
        if (matches.Length > 1)
            return new BusinessRuleViolationError("Multiple matching knowledge relationships exist.")
                .ToFailureResult<RelationshipTarget>();
        return new RelationshipTarget(target.Reference, matches[0]).ToResult();
    }

    private sealed record RelationshipTarget(string Reference, KnowledgeEdgeModel? Edge);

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

    private Guid? ReadAliasDocumentId(string reference)
    {
        var value = transaction.Context.KnowledgeAliases.AsNoTracking()
            .Where(alias => alias.OldReference == reference)
            .Select(alias => alias.DocumentId)
            .FirstOrDefault();
        return value is null ? null : Guid.Parse(value);
    }
}
