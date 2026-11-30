using System.Security.Cryptography;
using System.Text;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Knowledge;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeSourceSynchronizer(SqliteTransaction transaction)
{
    private readonly SqliteKnowledgeProjectionWriter projections = new(transaction);

    internal IReadOnlyList<string> SourcePaths() => transaction.Context.KnowledgeDocumentSources
        .Select(source => source.Resource).Distinct().AsEnumerable()
        .Select(resource => resource.StartsWith("source:", StringComparison.Ordinal) ? resource[7..] : resource)
        .Where(path => !Uri.TryCreate(path, UriKind.Absolute, out _) && KnowledgeReference.RepositorySource(path).IsSuccess)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal void SyncLocalSources(string root, bool verifyOnly) =>
        ProjectSources(KnowledgeGitEvents.ReadSources(root, KnowledgeGitEvents.ReadHead(root), SourcePaths()), verifyOnly);

    internal void ProjectSources(IReadOnlyList<KnowledgeRepositorySource> sources, bool verifyOnly)
    {
        var context = transaction.Context;
        var existing = context.KnowledgeDocuments.AsNoTracking().Where(d => d.Owner == "source")
            .ToDictionary(d => d.Reference, StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var (path, state, content) in sources)
        {
            var reference = "source:" + path;
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            existing.Remove(reference, out var document);
            if (document != null && document.Markdown == content && document.ContentHash == hash
                && context.KnowledgeSourceDocuments.Any(s => s.DocumentId == document.Id && s.SourcePath == path
                    && s.SourceHash == hash && s.State == state)
                && context.KnowledgeFts.Any(f => f.DocumentId == document.Id && f.Reference == reference && f.Content == content))
                continue;
            if (verifyOnly)
                throw new InvalidDataException($"The local source projection differs from the checkout: {reference}.");

            var id = document == null ? Guid.NewGuid() : Guid.Parse(document.Id);
            var revision = checked((document?.Revision ?? 0) + 1);
            projections.ProjectSnapshot(new WorkspaceDocumentState(id, reference, "Source", content, path, "", "Stable", revision,
                document?.CreatedAt ?? now, document == null ? null : now, hash, null, [], [], [], []));
            var key = id.ToString("D");
            context.Database.ExecuteSqlInterpolated($"UPDATE knowledge_documents SET owner = 'source' WHERE id = {key}");
            context.Database.ExecuteSqlInterpolated($"""
                INSERT INTO knowledge_source_documents(document_id, source_path, source_hash, refreshed_at, state)
                VALUES({key}, {path}, {hash}, {now}, {state})
                ON CONFLICT(document_id) DO UPDATE SET source_path=excluded.source_path, source_hash=excluded.source_hash,
                    refreshed_at=excluded.refreshed_at, state=excluded.state
                """);
        }
        if (verifyOnly && existing.Count != 0)
            throw new InvalidDataException("The workspace has unreferenced source projections.");
        foreach (var stale in existing.Values)
        {
            context.KnowledgeSourceDocuments.Where(s => s.DocumentId == stale.Id).ExecuteDelete();
            context.KnowledgeFts.Where(f => f.DocumentId == stale.Id).ExecuteDelete();
            context.KnowledgeRevisions.Where(r => r.DocumentId == stale.Id).ExecuteDelete();
            context.KnowledgeDocuments.Where(d => d.Id == stale.Id).ExecuteDelete();
            SqliteKnowledgeRows.AddChange(
                context, "source_removed", stale.Reference, null, "content", DateTimeOffset.UtcNow);
        }
    }
}
