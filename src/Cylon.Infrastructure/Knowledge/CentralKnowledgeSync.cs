using Microsoft.Data.Sqlite;

namespace Cylon.Infrastructure.Knowledge;

public sealed record CentralKnowledgeSyncResult(IReadOnlyList<KnowledgeEventFile> Events, IReadOnlyList<Guid> Conflicts);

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
        using var query = db.CreateCommand();
        query.CommandText = "SELECT event_id,payload FROM knowledge_outbox ORDER BY event_id";
        using var rows = query.ExecuteReader();
        var all = new List<KnowledgeEventFile>();
        while (rows.Read()) all.Add(new(rows.GetString(0), (byte[])rows[1]));
        return new(all, result.Conflicts);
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

}
