using System.Security.Cryptography;
using System.Text;
using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Knowledge;

public sealed record CentralKnowledgeSyncResult(IReadOnlyList<KnowledgeEventFile> Events, IReadOnlyList<Guid> Conflicts, IReadOnlyList<string> SourcePaths, string Snapshot);

public static class CentralKnowledgeSync
{
    public static CentralKnowledgeSyncResult Reconcile(KnowledgeWorkspace workspace, IReadOnlyList<KnowledgeEventFile> events)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = workspace.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true,
            DefaultTimeout = 30
        }.ToString());
        db.Open();
        var result = KnowledgeWorkspaceBootstrap.Apply(db, events, events.Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
            false, workspace.Root, () => { }, central: true);
        return new(result.Events, result.Conflicts, result.SourcePaths, Snapshot(result.Events.Select(file => file.Id)));
    }

    public static CentralKnowledgeSyncResult Resolve(KnowledgeWorkspace workspace, string chosenLeaf)
    {
        var current = Reconcile(workspace, []);
        var files = current.Events.ToDictionary(f => f.Id, StringComparer.Ordinal);
        if (!files.TryGetValue(chosenLeaf, out var chosenFile))
            throw new InvalidDataException("The selected event is unknown.");
        var chosen = KnowledgeEventCodec.Decode(chosenFile).Document;
        var replay = KnowledgeEventReplay.Replay(files.Values);
        if (!replay.Leaves.TryGetValue(chosen.Id, out var leaves) || leaves.Count < 2 || !leaves.Contains(chosenLeaf))
            throw new InvalidDataException("The selected event is not a conflicted leaf.");
        var states = leaves.Select(id => KnowledgeEventCodec.Decode(files[id]).Document).ToArray();
        var timestamp = DateTimeOffset.UtcNow.ToString("O");
        var aliases = states.SelectMany(s => s.Aliases.Append(new(s.Reference, timestamp)))
            .Where(a => a.Reference != chosen.Reference).DistinctBy(a => a.Reference).ToArray();
        var resolved = chosen with { Revision = checked(states.Max(s => s.Revision) + 1), UpdatedAt = timestamp, Aliases = aliases };
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = workspace.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true,
            DefaultTimeout = 30
        }.ToString());
        db.Open();
        KnowledgeWorkspaceBootstrap.Apply(db, [], [], false, workspace.Root, () => { }, new(resolved, leaves), central: true);
        return Reconcile(workspace, []);
    }

    public static bool TryComplete(KnowledgeWorkspace workspace, string snapshot, IReadOnlyList<KnowledgeRepositorySource> sources)
    {
        var options = new DbContextOptionsBuilder<SqlitePersistenceContext>().UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = workspace.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true,
            DefaultTimeout = 30
        }.ToString()).Options;
        using var context = new SqlitePersistenceContext(options);
        using var transaction = new Persistence.SqliteTransaction(context);
        transaction.Begin();
        // Validate under the same write transaction that projects sources.
        var retainedIds = context.Database.SqlQueryRaw<string>("SELECT event_id AS Value FROM knowledge_outbox").ToArray();
        if (!StringComparer.Ordinal.Equals(snapshot, Snapshot(retainedIds)))
            return false;

        var synchronizer = new SqliteKnowledgeSourceSynchronizer(transaction);
        if (!sources.Select(source => source.Path).Order(StringComparer.Ordinal).SequenceEqual(synchronizer.SourcePaths()))
            throw new InvalidDataException("The supplied sources do not match the workspace's current source paths.");
        synchronizer.ProjectSources(sources, verifyOnly: false);
        transaction.Transaction!.Commit();
        return true;
    }

    private static string Snapshot(IEnumerable<string> eventIds) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(eventIds.Order(StringComparer.Ordinal)))));
}
