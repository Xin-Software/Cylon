using System.Globalization;
using Cylon.Infrastructure.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed partial class SqliteKnowledgeCorpusStore
{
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
                ProjectDocument(state);
    }

    private void ProjectDocument(WorkspaceDocumentState state)
    {
        var context = transaction.Context;
        var id = state.Id.ToString("D");
        var document = new StoredKnowledgeDocument(state.Reference, state.Kind, state.Markdown, state.Title,
            state.Description, state.Type, state.Lifecycle, state.ContentHash, state.Tags.ToArray(), state.Sources.ToArray());
        var created = DateTimeOffset.Parse(state.CreatedAt, CultureInfo.InvariantCulture);
        DateTimeOffset? updated = state.UpdatedAt == null ? null : DateTimeOffset.Parse(state.UpdatedAt, CultureInfo.InvariantCulture);
        string indexingState = RequiresEmbedding(document) ? "pending" : "not_applicable";
        var rows = context.KnowledgeDocuments.Where(d => d.Id == id).ExecuteUpdate(set => set
            .SetProperty(d => d.Reference, state.Reference).SetProperty(d => d.Markdown, state.Markdown)
            .SetProperty(d => d.Title, state.Title).SetProperty(d => d.Description, state.Description)
            .SetProperty(d => d.Lifecycle, state.Lifecycle).SetProperty(d => d.Revision, state.Revision)
            .SetProperty(d => d.UpdatedAt, state.UpdatedAt).SetProperty(d => d.ContentHash, state.ContentHash)
            .SetProperty(d => d.EmbeddingState, indexingState));
        if (rows == 0)
            InsertDocument(state.Id, document, state.Revision, created, updated, indexingState);

        ReplaceCurrentFields(state.Id, document);
        if (!context.KnowledgeRevisions.Any(r => r.DocumentId == id && r.Revision == state.Revision))
            InsertRevision(state.Id, document, state.Revision, "git", updated ?? created, "replayed");

        context.KnowledgeAliases.Where(a => a.DocumentId == id).ExecuteDelete();
        context.ChangeTracker.Clear();
        foreach (var alias in state.Aliases)
            context.KnowledgeAliases.Add(new KnowledgeAliasModel { OldReference = alias.Reference, DocumentId = id, CreatedAt = alias.CreatedAt });
        context.SaveChanges();
        RefreshFts(state.Id, document);
        QueueIndexingJob(state.Id, state.Revision, document, updated ?? created);
        SqliteKnowledgeRows.AddChange(
            context, "replayed", state.Reference, state.Revision, "content", updated ?? created);
        context.ChangeTracker.Clear();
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
