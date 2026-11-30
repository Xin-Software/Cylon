using Cylon.Infrastructure.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeReplayWriter(SqliteTransaction transaction)
{
    private readonly SqliteKnowledgeProjectionWriter projections = new(transaction);

    internal void ProjectHistory(Guid documentId, IReadOnlyList<WorkspaceDocumentState> history)
    {
        var context = transaction.Context;
        var id = documentId.ToString("D");
        var previousReferences = context.KnowledgeDocuments.Where(d => d.Id == id).Select(d => d.Reference)
            .Concat(context.KnowledgeAliases.Where(a => a.DocumentId == id).Select(a => a.OldReference)).ToArray();
        context.KnowledgeEdges.Where(e => previousReferences.Contains(e.FromReference)).ExecuteDelete();

        var revisions = history.Select(d => d.Revision).ToArray();
        context.KnowledgeRevisions.Where(r => r.DocumentId == id && !revisions.Contains(r.Revision)).ExecuteDelete();
        context.KnowledgeEmbeddings.Where(e => e.DocumentId == id && !revisions.Contains(e.Revision)).ExecuteDelete();
        context.KnowledgeIndexingJobs.Where(j => j.DocumentId == id && !revisions.Contains(j.Revision)).ExecuteDelete();
        context.KnowledgeEdgeHistory.Where(e => previousReferences.Contains(e.EvidenceReference)
            && !revisions.Contains(e.EvidenceRevision)).ExecuteDelete();

        var existing = context.KnowledgeRevisions.Where(r => r.DocumentId == id).Select(r => r.Revision).ToHashSet();
        foreach (var state in history)
            if (state == history[^1] || !existing.Contains(state.Revision))
                projections.ProjectSnapshot(state);
    }

    internal void ProjectEdges(WorkspaceDocumentState state)
    {
        var context = transaction.Context;
        var references = state.Aliases.Select(a => a.Reference).Append(state.Reference).ToArray();
        context.KnowledgeEdges.Where(e => references.Contains(e.FromReference)).ExecuteDelete();
        foreach (var (edge, createdAt) in state.Relationships)
            context.KnowledgeEdges.Add(new KnowledgeEdgeModel
            {
                Id = edge.Id.ToString("D"), FromReference = edge.FromReference, ToReference = edge.ToReference,
                Relation = edge.Relation, Origin = edge.Origin, EvidenceReference = edge.EvidenceReference,
                EvidenceRevision = edge.EvidenceRevision, EvidenceLocation = edge.EvidenceLocation, Context = edge.Context,
                Anchor = edge.Anchor, OriginalTarget = edge.OriginalTarget, Resolved = edge.IsResolved, CreatedAt = createdAt
            });
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }
}
