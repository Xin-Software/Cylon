using System.Globalization;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal static class SqliteKnowledgeRows
{
    public static long AddChange(
        SqlitePersistenceContext context,
        string operation,
        string reference,
        int? revision,
        string kind,
        DateTimeOffset now)
    {
        var change = new KnowledgeChangeModel
        {
            Operation = operation,
            Reference = reference,
            Revision = revision,
            ChangeKind = kind,
            ChangedAt = Format(now)
        };
        context.KnowledgeChanges.Add(change);
        context.SaveChanges();
        return change.Sequence;
    }

    public static StoredDocument? ReadDocument(SqlitePersistenceContext context, string reference)
    {
        var document = (from item in context.KnowledgeDocuments.AsNoTracking()
                        join alias in context.KnowledgeAliases.AsNoTracking()
                            on item.Id equals alias.DocumentId into aliases
                        from alias in aliases.DefaultIfEmpty()
                        where item.Reference == reference || alias!.OldReference == reference
                        select item).FirstOrDefault();
        return document is null ? null : ToStoredDocument(context, document);
    }

    public static StoredDocument? ReadDocument(SqlitePersistenceContext context, Guid id)
    {
        var documentId = id.ToString("D");
        var document = context.KnowledgeDocuments.AsNoTracking()
            .FirstOrDefault(item => item.Id == documentId);
        return document is null ? null : ToStoredDocument(context, document);
    }

    public static KnowledgeRelationshipReadModel ToRelationshipReadModel(KnowledgeEdgeModel edge) =>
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

    public static StoredDocument ToStoredDocument(SqlitePersistenceContext context, KnowledgeDocumentModel document)
    {
        var documentId = document.Id;
        var tags = context.KnowledgeDocumentTags.AsNoTracking()
            .Where(item => item.DocumentId == documentId)
            .OrderBy(item => item.Position)
            .Select(item => item.Tag)
            .ToArray();
        var sources = context.KnowledgeDocumentSources.AsNoTracking()
            .Where(item => item.DocumentId == documentId)
            .OrderBy(item => item.Position)
            .Select(item => new { item.Resource, item.CitationId, item.Title })
            .ToArray()
            .Select(item => new KnowledgeSourceLink(item.Resource, item.CitationId, item.Title))
            .ToArray();
        var type = context.KnowledgeTypes.AsNoTracking()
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

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    internal sealed record StoredDocument(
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
