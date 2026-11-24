using Cylon.Infrastructure.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore
{
    internal WorkspaceDocumentState ReadEventDocument(Guid documentId)
    {
        var id = documentId.ToString("D");
        var row = transaction.Context.KnowledgeDocuments.AsNoTracking().Single(d => d.Id == id);
        var document = SqliteKnowledgeRows.ToStoredDocument(transaction.Context, row);
        var aliases = transaction.Context.KnowledgeAliases.AsNoTracking().Where(a => a.DocumentId == id)
            .OrderBy(a => a.OldReference).Select(a => new WorkspaceAliasState(a.OldReference, a.CreatedAt)).ToArray();
        var relationships = transaction.Context.KnowledgeEdges.AsNoTracking().Where(e => e.FromReference == row.Reference)
            .OrderBy(e => e.Id).AsEnumerable()
            .Select(e => new WorkspaceRelationshipState(SqliteKnowledgeRows.ToRelationshipReadModel(e), e.CreatedAt))
            .ToArray();
        return new WorkspaceDocumentState(documentId, row.Reference, row.Kind, row.Markdown, row.Title, row.Description,
            row.Lifecycle, row.Revision, row.CreatedAt, row.UpdatedAt, row.ContentHash, document.ConceptType,
            document.Tags, document.Sources, aliases, relationships);
    }

    private string[] EventParents(Guid documentId) =>
        transaction.Context.Database.SqlQuery<string>(
            $"SELECT event_id AS Value FROM knowledge_event_heads WHERE document_id = {documentId.ToString("D")} ORDER BY event_id")
            .ToArray();

    private void CaptureEvent(Guid documentId, bool creating = false)
    {
        if (!captureWorkspaceEvents) return;
        var parents = EventParents(documentId);
        if (parents.Length != (creating ? 0 : 1))
            throw new InvalidDataException("The workspace document has unexpected event heads.");

        var document = ReadEventDocument(documentId);
        var file = KnowledgeEventCodec.Encode(new KnowledgeEvent(document, parents));
        var db = transaction.Context.Database;
        var id = documentId.ToString("D");
        db.ExecuteSqlInterpolated($"INSERT INTO knowledge_outbox(event_id,payload) VALUES ({file.Id},{file.Bytes})");
        db.ExecuteSqlInterpolated($"DELETE FROM knowledge_event_heads WHERE document_id = {id}");
        db.ExecuteSqlInterpolated($"INSERT INTO knowledge_event_heads(document_id,event_id) VALUES ({id},{file.Id})");
    }
}
