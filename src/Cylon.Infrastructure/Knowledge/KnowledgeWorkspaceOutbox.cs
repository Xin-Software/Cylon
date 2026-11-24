using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Cylon.Infrastructure.Persistence;

namespace Cylon.Infrastructure.Knowledge;

public static class KnowledgeWorkspaceOutbox
{
    public static IReadOnlyList<string> Export(KnowledgeWorkspaceRegistry registry, Guid workspaceId)
    {
        var workspace = GetWorkspace(registry, workspaceId);
        using var db = Open(workspace);
        using var read = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = read;
        command.CommandText = "SELECT event_id,payload FROM knowledge_outbox ORDER BY event_id";
        using var rows = command.ExecuteReader();
        var ids = new List<string>();
        var directory = Path.Combine(workspace.Root, KnowledgeGitEvents.DirectoryName);
        while (rows.Read())
        {
            var file = new KnowledgeEventFile(rows.GetString(0), (byte[])rows[1]);
            KnowledgeEventCodec.Decode(file);
            Directory.CreateDirectory(directory);
            if (new DirectoryInfo(directory).LinkTarget != null)
                throw new IOException("The event directory cannot be a symbolic link.");
            WriteImmutableFile(directory, file);
            ids.Add(file.Id);
        }
        GetWorkspace(registry, workspaceId);
        return ids;
    }

    public static void Acknowledge(KnowledgeWorkspaceRegistry registry, Guid workspaceId)
    {
        var workspace = GetWorkspace(registry, workspaceId);
        var committed = KnowledgeGitEvents.ReadCommitted(workspace.Root).ToDictionary(file => file.Id, StringComparer.Ordinal);
        using var db = Open(workspace);
        using var tx = db.BeginTransaction();
        using var read = db.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT event_id, payload FROM knowledge_outbox";
        var confirmed = new List<(string Event, Guid Document)>();
        using (var rows = read.ExecuteReader())
        {
            while (rows.Read())
            {
                if (!committed.TryGetValue(rows.GetString(0), out var file))
                    continue;
                if (!file.Bytes.AsSpan().SequenceEqual((byte[])rows[1]))
                    throw new InvalidDataException($"Committed event {file.Id} differs from its pending bytes.");
                confirmed.Add((file.Id, KnowledgeEventCodec.Decode(file).Document.Id));
            }
        }
        foreach (var (id, document) in confirmed)
        {
            using var acknowledge = db.CreateCommand();
            acknowledge.Transaction = tx;
            acknowledge.CommandText = """
                INSERT INTO knowledge_applied_events(event_id, document_id) VALUES ($event,$document)
                ON CONFLICT(event_id) DO NOTHING;
                DELETE FROM knowledge_outbox WHERE event_id = $event;
                """;
            acknowledge.Parameters.AddWithValue("$event", id);
            acknowledge.Parameters.AddWithValue("$document", document.ToString("D"));
            acknowledge.ExecuteNonQuery();
        }
        using var context = new SqlitePersistenceContext(new DbContextOptionsBuilder<SqlitePersistenceContext>().UseSqlite(db).Options);
        context.Database.UseTransaction(tx);
        using var unit = new Persistence.SqliteTransaction(context);
        new SqliteKnowledgeSourceSynchronizer(unit).SyncLocalSources(workspace.Root, verifyOnly: false);
        GetWorkspace(registry, workspaceId);
        tx.Commit();
    }

    public static IReadOnlyList<string> Leaves(KnowledgeWorkspace workspace, Guid document)
    {
        using var db = Open(workspace);
        using var query = db.CreateCommand();
        query.CommandText = "SELECT event_id FROM knowledge_event_heads WHERE document_id = $doc ORDER BY event_id";
        query.Parameters.AddWithValue("$doc", document.ToString("D"));
        using var rows = query.ExecuteReader();
        var leaves = new List<string>();
        while (rows.Read()) leaves.Add(rows.GetString(0));
        return leaves;
    }

    public static void ChooseResolution(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string[] parents)
    {
        var workspace = GetWorkspace(registry, workspaceId);
        var files = KnowledgeGitEvents.ReadCommitted(workspace.Root).ToDictionary(file => file.Id, StringComparer.Ordinal);
        using (var db = Open(workspace))
        using (var query = db.CreateCommand())
        {
            query.CommandText = "SELECT event_id,payload FROM knowledge_outbox";
            using var rows = query.ExecuteReader();
            while (rows.Read()) files.TryAdd(rows.GetString(0), new(rows.GetString(0), (byte[])rows[1]));
        }
        var states = parents.Select(id => files.TryGetValue(id, out var file)
            ? KnowledgeEventCodec.Decode(file).Document : throw new InvalidDataException($"Unknown event {id}.")).ToArray();
        var chosen = states[0];
        var timestamp = DateTimeOffset.UtcNow.ToString("O");
        var aliases = states.SelectMany(s => s.Aliases.Append(new(s.Reference, timestamp)))
            .Where(a => a.Reference != chosen.Reference).DistinctBy(a => a.Reference).ToArray();
        var resolution = chosen with { Revision = checked(states.Max(s => s.Revision) + 1), UpdatedAt = timestamp, Aliases = aliases };
        Resolve(registry, workspaceId, new(resolution, parents));
    }

    public static KnowledgeBootstrapResult Resolve(KnowledgeWorkspaceRegistry registry, Guid workspaceId, KnowledgeEvent resolution)
    {
        var workspace = GetWorkspace(registry, workspaceId);
        var committed = KnowledgeGitEvents.ReadCommitted(workspace.Root);
        using var db = Open(workspace);
        return KnowledgeWorkspaceBootstrap.Apply(db, committed, committed.Select(f => f.Id).ToHashSet(StringComparer.Ordinal),
            false, workspace.Root, () => GetWorkspace(registry, workspaceId), resolution);
    }

    private static KnowledgeWorkspace GetWorkspace(KnowledgeWorkspaceRegistry registry, Guid workspaceId) =>
        registry.Resolve(workspaceId) ?? throw new InvalidOperationException("Unknown knowledge workspace.");

    private static SqliteConnection Open(KnowledgeWorkspace workspace)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = workspace.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }

    internal static void WriteImmutableFile(string directory, KnowledgeEventFile file)
    {
        var path = Path.Combine(directory, file.Id);
        if (!File.Exists(path))
        {
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    output.Write(file.Bytes);
                try
                {
                    File.Move(temporary, path);
                    return;
                }
                catch (IOException) when (File.Exists(path))
                {
                    // A concurrent exporter published the event.
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        if (new FileInfo(path).LinkTarget != null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(file.Bytes))
            throw new InvalidDataException($"Existing event file {file.Id} differs from the pending event.");
    }
}
