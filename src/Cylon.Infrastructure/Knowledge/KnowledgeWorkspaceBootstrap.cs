using Cylon.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cylon.Infrastructure.Knowledge;

public sealed record KnowledgeBootstrapResult(bool UsedSnapshot, IReadOnlyList<Guid> Conflicts, IReadOnlyList<KnowledgeEventFile> Events, IReadOnlyList<string> SourcePaths);

public static class KnowledgeWorkspaceBootstrap
{
    public static KnowledgeBootstrapResult Initialize(KnowledgeWorkspaceRegistry registry, Guid workspaceId)
    {
        var workspace = registry.Resolve(workspaceId) ?? throw new InvalidOperationException("Unknown knowledge workspace.");
        var committed = KnowledgeGitEvents.ReadCommitted(workspace.Root);
        void VerifyBranch()
        {
            if (registry.Resolve(workspaceId) != workspace)
                throw new WorkspaceBranchException("The knowledge workspace registration changed during initialization.");
        }
        var ids = committed.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        Directory.CreateDirectory(Path.GetDirectoryName(workspace.DatabasePath)!);
        if (!File.Exists(workspace.DatabasePath))
        {
            string temporary = workspace.DatabasePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                bool snapshot;
                KnowledgeBootstrapResult result;
                using (var db = Open(temporary))
                {
                    var main = registry.Main;
                    snapshot = main != null && main.Id != workspaceId && File.Exists(main.DatabasePath)
                        && TrySnapshot(main.DatabasePath, db, ids);
                    if (!snapshot) Execute(db, SqliteDatabase.WorkspaceSchemaSql);
                    result = Apply(db, committed, ids, snapshot, workspace.Root, VerifyBranch);
                }
                VerifyBranch();
                try
                {
                    File.Move(temporary, workspace.DatabasePath);
                    return result;
                }
                catch (IOException) when (File.Exists(workspace.DatabasePath))
                {
                    // Another initializer published a complete projection first.
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        using var existing = Open(workspace.DatabasePath);
        return Apply(existing, committed, ids, false, workspace.Root, VerifyBranch);
    }

    internal static KnowledgeBootstrapResult Apply(SqliteConnection db, IReadOnlyList<KnowledgeEventFile> committed,
        HashSet<string> committedIds, bool usedSnapshot, string root, Action verifyBranch, KnowledgeEvent? resolution = null, bool central = false)
    {
        using var version = Command(db, null, "PRAGMA user_version");
        if (Convert.ToInt32(version.ExecuteScalar()) != 1)
            throw new InvalidDataException("Unsupported knowledge workspace schema version.");
        Execute(db, "PRAGMA journal_mode = WAL");
        var options = new DbContextOptionsBuilder<SqlitePersistenceContext>().UseSqlite(db).Options;
        using var context = new SqlitePersistenceContext(options);
        using var unit = new Persistence.SqliteTransaction(context);
        unit.Begin();
        var tx = (Microsoft.Data.Sqlite.SqliteTransaction)unit.Transaction!.GetDbTransaction();
        var applied = ReadStrings(db, tx, "SELECT event_id FROM knowledge_applied_events");
        if (!central && !applied.IsSubsetOf(committedIds))
            throw new InvalidDataException("Committed knowledge events disappeared from the workspace history.");

        var files = committed.ToDictionary(f => f.Id, StringComparer.Ordinal);
        using (var command = Command(db, tx, "SELECT event_id, payload FROM knowledge_outbox"))
        using (var pending = command.ExecuteReader())
            while (pending.Read())
            {
                var file = new KnowledgeEventFile(pending.GetString(0), (byte[])pending[1]);
                if (files.TryGetValue(file.Id, out var match) && !file.Bytes.AsSpan().SequenceEqual(match.Bytes))
                    throw new InvalidDataException("A committed event differs from its pending bytes.");
                files[file.Id] = file;
            }

        if (resolution != null)
            QueueResolution(db, tx, files, resolution);
        var replay = KnowledgeEventReplay.Replay(files.Values, out var verified);
        if (central)
            foreach (var file in committed)
            {
                using var save = Command(db, tx, "INSERT OR IGNORE INTO knowledge_outbox(event_id,payload) VALUES ($event,$payload)");
                save.Parameters.AddWithValue("$event", file.Id);
                save.Parameters.AddWithValue("$payload", file.Bytes);
                save.ExecuteNonQuery();
            }
        var priorHeads = ReadStrings(db, tx, "SELECT event_id FROM knowledge_event_heads");
        var heads = replay.Leaves.Values.SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
        if (!heads.SetEquals(priorHeads))
        {
            var projection = new SqliteKnowledgeReplayWriter(unit);
            var current = new Dictionary<Guid, WorkspaceDocumentState>();
            foreach (var (documentId, leaves) in replay.Leaves)
            {
                var history = KnowledgeEventReplay.SharedHistory(verified, leaves);
                current.Add(documentId, history[^1]);
                if (!leaves.All(priorHeads.Contains))
                    projection.ProjectHistory(documentId, history);
            }
            // A conflicted document exposes its last common state until a resolution joins the leaves.
            KnowledgeEventReplay.ResolveReferences(current);
            foreach (var state in current.Values)
                projection.ProjectEdges(state);
            Execute(db, "DELETE FROM knowledge_event_heads", tx);
            foreach (var (id, leaves) in replay.Leaves)
                foreach (var leaf in leaves)
                    InsertEvent(db, tx, "INSERT INTO knowledge_event_heads(document_id,event_id) VALUES ($doc,$event)", id, leaf);
        }

        foreach (var file in committed.Where(file => !applied.Contains(file.Id)))
            InsertEvent(db, tx, "INSERT INTO knowledge_applied_events(document_id,event_id) VALUES ($doc,$event)",
                verified[file.Id].Document.Id, file.Id);
        var sources = new SqliteKnowledgeSourceSynchronizer(unit);
        IReadOnlyList<string> sourcePaths = [];
        if (central)
            sourcePaths = sources.SourcePaths();
        else
            sources.SyncLocalSources(root, verifyOnly: false);
        verifyBranch();
        tx.Commit();
        return new(usedSnapshot, replay.Leaves.Where(e => e.Value.Count > 1).Select(e => e.Key).Order().ToArray(),
            files.Values.OrderBy(file => file.Id, StringComparer.Ordinal).ToArray(), sourcePaths);
    }

    private static void QueueResolution(SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction tx,
        Dictionary<string, KnowledgeEventFile> files, KnowledgeEvent resolution)
    {
        if (resolution.Parents.Count < 2)
            throw new InvalidOperationException("A resolution requires at least two conflicting leaves.");
        var file = KnowledgeEventCodec.Encode(resolution);
        if (files.ContainsKey(file.Id)) return;

        var current = KnowledgeEventReplay.Replay(files.Values);
        if (!current.Leaves.TryGetValue(resolution.Document.Id, out var parents)
            || !parents.ToHashSet(StringComparer.Ordinal).SetEquals(resolution.Parents))
            throw new InvalidOperationException("The resolution must name every current leaf of the document fork.");
        files.Add(file.Id, file);
        using var save = Command(db, tx, "INSERT INTO knowledge_outbox(event_id,payload) VALUES ($event,$payload)");
        save.Parameters.AddWithValue("$event", file.Id);
        save.Parameters.AddWithValue("$payload", file.Bytes);
        save.ExecuteNonQuery();
    }

    private static bool TrySnapshot(string path, SqliteConnection destination, HashSet<string> target)
    {
        using var source = Open(path, SqliteOpenMode.ReadOnly);
        using var read = source.BeginTransaction(deferred: true);
        // Source-owned projections depend on local files. Rebuild them in the destination workspace.
        using var pending = Command(source, read, """
            SELECT EXISTS(SELECT 1 FROM knowledge_outbox)
            """);
        if ((long)pending.ExecuteScalar()! != 0 || !ReadStrings(source, read,
                "SELECT event_id FROM knowledge_applied_events").IsSubsetOf(target))
            return false;

        // Hold the same read snapshot across the eligibility checks and SQLite online backup.
        using var copy = Open(":memory:");
        source.BackupDatabase(copy);
        read.Commit();
        Execute(copy, """
            PRAGMA secure_delete = ON;
            DROP TABLE knowledge_reviews;
            DROP TABLE audit_entries;
            DELETE FROM knowledge_changes WHERE change_kind IN ('review', 'indexing');
            DELETE FROM knowledge_source_documents;
            DELETE FROM knowledge_revisions WHERE document_id IN (SELECT id FROM knowledge_documents WHERE owner = 'source');
            DELETE FROM knowledge_documents WHERE owner = 'source';
            DELETE FROM knowledge_changes WHERE reference LIKE 'source:%';
            DELETE FROM knowledge_documents_fts;
            INSERT INTO knowledge_documents_fts(document_id,reference,title,description,tags,content)
            SELECT d.id, d.reference, d.title, d.description,
                   COALESCE((SELECT group_concat(tag,' ') FROM
                       (SELECT tag FROM knowledge_document_tags WHERE document_id = d.id ORDER BY position)), ''),
                   d.markdown FROM knowledge_documents d;
            DELETE FROM knowledge_embeddings;
            DELETE FROM knowledge_indexing_jobs;
            DELETE FROM knowledge_corpus_meta;
            UPDATE knowledge_documents SET embedding_state = CASE kind WHEN 'Concept' THEN 'pending' ELSE 'not_applicable' END;
            """);
        Execute(copy, SqliteDatabase.WorkspaceLocalHistorySql);
        using (var cmd = copy.CreateCommand())
        {
            cmd.CommandText = "SELECT id, revision, content_hash FROM knowledge_documents WHERE kind = 'Concept'";
            var jobs = new List<(string Id, int Revision, string Hash)>();
            using (var rows = cmd.ExecuteReader())
                while (rows.Read()) jobs.Add((rows.GetString(0), rows.GetInt32(1), rows.GetString(2)));
            foreach (var (id, revision, hash) in jobs)
            {
                using var insert = Command(copy, null, """
                    INSERT INTO knowledge_indexing_jobs(id,document_id,revision,content_hash,state,requested_at)
                    VALUES($job,$id,$revision,$hash,'pending',$time)
                    """);
                insert.Parameters.AddWithValue("$job", Guid.NewGuid().ToString("D"));
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$revision", revision);
                insert.Parameters.AddWithValue("$hash", hash);
                insert.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
                insert.ExecuteNonQuery();
            }
        }
        Execute(copy, "VACUUM");
        copy.BackupDatabase(destination);
        return true;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }

    private static void InsertEvent(SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction tx,
        string sql, Guid document, string hash)
    {
        using var cmd = Command(db, tx, sql);
        cmd.Parameters.AddWithValue("$doc", document.ToString("D"));
        cmd.Parameters.AddWithValue("$event", hash);
        cmd.ExecuteNonQuery();
    }

    private static HashSet<string> ReadStrings(SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction tx, string sql)
    {
        using var cmd = Command(db, tx, sql);
        using var rows = cmd.ExecuteReader();
        var values = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read()) values.Add(rows.GetString(0));
        return values;
    }

    private static SqliteCommand Command(SqliteConnection db, Microsoft.Data.Sqlite.SqliteTransaction? tx, string sql)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private static void Execute(SqliteConnection db, string sql, Microsoft.Data.Sqlite.SqliteTransaction? tx = null)
    {
        using var command = Command(db, tx, sql);
        command.ExecuteNonQuery();
    }
}
