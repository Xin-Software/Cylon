using System.Globalization;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Framework;
using static Cylon.Infrastructure.Persistence.SqliteKnowledgeDocumentRows;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeProjectionWriter(SqliteTransaction transaction)
{
    private const int EdgeHistoryArchiveBatchSize = 64;
    private readonly SqliteKnowledgeDocumentRows rows = new(transaction);

    internal void RefreshDocument(KnowledgeDocumentModel document, DateTimeOffset now)
    {
        QueueIndexingJob(document, now);
        RefreshFts(document);
    }

    internal void ResolveIncomingEdges(string reference) =>
        transaction.Context.KnowledgeEdges
            .Where(edge => edge.ToReference == reference)
            .ExecuteUpdate(update => update.SetProperty(edge => edge.Resolved, true));

    internal void MoveEdges(string previousReference, string nextReference, int revision, DateTimeOffset changedAt)
    {
        ArchiveEdges(previousReference, changedAt);
        var context = transaction.Context;
        context.KnowledgeEdges
            .Where(edge => edge.EvidenceReference == previousReference)
            .ExecuteUpdate(update => update
                .SetProperty(edge => edge.FromReference, nextReference)
                .SetProperty(edge => edge.EvidenceReference, nextReference)
                .SetProperty(edge => edge.EvidenceRevision, revision));
        context.KnowledgeEdges
            .Where(edge => edge.FromReference == previousReference)
            .ExecuteUpdate(update => update.SetProperty(edge => edge.FromReference, nextReference));
        context.KnowledgeEdges
            .Where(edge => edge.ToReference == previousReference)
            .ExecuteUpdate(update => update.SetProperty(edge => edge.ToReference, nextReference));
    }

    internal void AddInitialEdges(
        string sourceReference, IEnumerable<(string TargetReference, string Relation)> relationships,
        int revision, DateTimeOffset createdAt)
    {
        transaction.Context.KnowledgeEdges.AddRange(relationships.Select(relationship =>
            NewAuthoredEdge(sourceReference, relationship.TargetReference, relationship.Relation, revision, createdAt,
                "Explicit relationship supplied during concept creation.")));
        transaction.Context.SaveChanges();
    }

    internal KnowledgeEdgeModel AddAuthoredEdge(
        string sourceReference, string targetReference, string relation, int revision, DateTimeOffset changedAt)
    {
        var edge = NewAuthoredEdge(sourceReference, targetReference, relation, revision, changedAt,
            "Explicit relationship added through the relationship API.");
        transaction.Context.KnowledgeEdges.Add(edge);
        transaction.Context.KnowledgeEdgeHistory.Add(ToHistoryModel(edge, changedAt));
        transaction.Context.SaveChanges();
        return edge;
    }

    private static KnowledgeEdgeModel NewAuthoredEdge(
        string sourceReference, string targetReference, string relation, int revision,
        DateTimeOffset changedAt, string context) =>
        new()
        {
            Id = GuidFactory.New().ToString("D"),
            FromReference = sourceReference,
            ToReference = targetReference,
            Relation = relation,
            Origin = KnowledgeRelationshipOrigin.AuthoredAssertion.ToString(),
            EvidenceReference = sourceReference,
            EvidenceRevision = revision,
            Context = context,
            Resolved = true,
            CreatedAt = Format(changedAt)
        };

    internal bool RemoveEdge(KnowledgeEdgeModel edge, DateTimeOffset changedAt)
    {
        var deleted = transaction.Context.KnowledgeEdges.Where(row => row.Id == edge.Id).ExecuteDelete();
        if (deleted != 1)
            return false;

        transaction.Context.KnowledgeEdgeHistory.Add(ToHistoryModel(edge, changedAt));
        transaction.Context.SaveChanges();
        return true;
    }

    internal void ProjectSnapshot(WorkspaceDocumentState state)
    {
        var context = transaction.Context;
        var id = state.Id.ToString("D");
        var created = DateTimeOffset.Parse(state.CreatedAt, CultureInfo.InvariantCulture);
        DateTimeOffset? updated = state.UpdatedAt == null ? null : DateTimeOffset.Parse(state.UpdatedAt, CultureInfo.InvariantCulture);
        var document = new KnowledgeDocumentModel
        {
            Id = id,
            Reference = state.Reference,
            Kind = state.Kind,
            Markdown = state.Markdown,
            Title = state.Title,
            Description = state.Description,
            ConceptType = state.Type,
            Lifecycle = state.Lifecycle,
            Revision = state.Revision,
            CreatedAt = Format(created),
            UpdatedAt = FormatOrNull(updated),
            ContentHash = state.ContentHash,
            Owner = "concept",
            EmbeddingState = InitialEmbeddingState(state.Kind),
            Tags = state.Tags.ToArray(),
            Sources = state.Sources.ToArray()
        };
        var updatedRows = context.KnowledgeDocuments.Where(d => d.Id == id).ExecuteUpdate(set => set
            .SetProperty(d => d.Reference, state.Reference).SetProperty(d => d.Markdown, state.Markdown)
            .SetProperty(d => d.Title, state.Title).SetProperty(d => d.Description, state.Description)
            .SetProperty(d => d.Lifecycle, state.Lifecycle).SetProperty(d => d.Revision, state.Revision)
            .SetProperty(d => d.UpdatedAt, state.UpdatedAt).SetProperty(d => d.ContentHash, state.ContentHash)
            .SetProperty(d => d.EmbeddingState, document.EmbeddingState));
        if (updatedRows == 0)
            rows.InsertDocument(document);

        rows.ReplaceCurrentFields(document);
        if (!context.KnowledgeRevisions.Any(r => r.DocumentId == id && r.Revision == state.Revision))
            rows.InsertRevision(document, "git", updated ?? created, "replayed");

        context.KnowledgeAliases.Where(a => a.DocumentId == id).ExecuteDelete();
        context.ChangeTracker.Clear();
        foreach (var alias in state.Aliases)
            context.KnowledgeAliases.Add(new KnowledgeAliasModel { OldReference = alias.Reference, DocumentId = id, CreatedAt = alias.CreatedAt });
        context.SaveChanges();
        RefreshFts(document);
        QueueIndexingJob(document, updated ?? created);
        SqliteKnowledgeRows.AddChange(
            context, "replayed", state.Reference, state.Revision, "content", updated ?? created);
        context.ChangeTracker.Clear();
    }

    private void QueueIndexingJob(
        KnowledgeDocumentModel document,
        DateTimeOffset now)
    {
        var context = transaction.Context;
        var documentId = document.Id;
        context.KnowledgeIndexingJobs
            .Where(job => job.DocumentId == documentId
                && (job.State == "pending" || job.State == "processing"))
            .ExecuteUpdate(update => update
                .SetProperty(job => job.State, "stale")
                .SetProperty(job => job.CompletedAt, Format(now)));
        if (!RequiresEmbedding(document.Kind))
            return;
        context.KnowledgeIndexingJobs.Add(new KnowledgeIndexingJobModel
        {
            Id = GuidFactory.New().ToString("D"),
            DocumentId = documentId,
            Revision = document.Revision,
            ContentHash = document.ContentHash,
            State = "pending",
            Attempts = 0,
            RequestedAt = Format(now)
        });
        context.SaveChanges();
    }

    internal static string InitialEmbeddingState(string kind) =>
        RequiresEmbedding(kind) ? "pending" : "not_applicable";

    private static bool RequiresEmbedding(string kind) => kind == "Concept";

    private void RefreshFts(KnowledgeDocumentModel document)
    {
        var context = transaction.Context;
        var id = document.Id;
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

    private void ArchiveEdges(string reference, DateTimeOffset changedAt)
    {
        var context = transaction.Context;
        var lastRowId = long.MinValue;
        while (true)
        {
            var batch = context.KnowledgeEdges.AsNoTracking()
                .Where(edge => edge.EvidenceReference == reference || edge.FromReference == reference
                    || edge.ToReference == reference)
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
}
