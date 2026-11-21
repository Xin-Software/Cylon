using Microsoft.Data.Sqlite;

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

    public static KnowledgeBootstrapResult Resolve(KnowledgeWorkspaceRegistry registry, Guid workspaceId, KnowledgeEvent resolution)
    {
        var workspace = GetWorkspace(registry, workspaceId);
        var committed = KnowledgeGitEvents.ReadCommitted(workspace.Root);
        using var db = Open(workspace);
        return KnowledgeWorkspaceBootstrap.Apply(db, committed, committed.Select(f => f.Id).ToHashSet(StringComparer.Ordinal),
            false, () => GetWorkspace(registry, workspaceId), resolution);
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
