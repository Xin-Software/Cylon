using System.Security.Cryptography;
using System.Text.Json;
using Cylon.Domain.Knowledge;
using Cylon.Infrastructure.Persistence;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using DatabaseTransaction = Microsoft.Data.Sqlite.SqliteTransaction;

namespace Cylon.Infrastructure.Knowledge;

public sealed record KnowledgeMigrationResult(string BackupPath, string Fingerprint, int Documents, int Relationships, int Reviews);

public static class KnowledgeBaselineMigration
{
    public static KnowledgeMigrationResult Run(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string sharedPath) =>
        Process(registry, workspaceId, sharedPath, migrate: true);

    public static KnowledgeMigrationResult Verify(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string sharedPath) =>
        Process(registry, workspaceId, sharedPath, migrate: false);

    public static KnowledgeMigrationResult? Cutover(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string sharedPath)
    {
        if (registry.Main?.Id != workspaceId)
            throw new InvalidOperationException("Run knowledge cutover in the registered main worktree.");
        using var db = Open(sharedPath, SqliteOpenMode.ReadOnly);
        using var version = db.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var sharedVersion = Convert.ToInt32(version.ExecuteScalar());
        if (sharedVersion == 15 || (sharedVersion == 16 && !HasLegacyKnowledge(version)))
            return null;
        return Process(registry, workspaceId, sharedPath, migrate: false, cutover: true);
    }

    private static KnowledgeMigrationResult Process(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string sharedPath, bool migrate, bool cutover = false)
    {
        var main = registry.Main;
        if (main is null || main.Id != workspaceId)
            throw new InvalidOperationException("Run knowledge migration in the registered main worktree.");

        // Reserve the old writer until the comparison and destination transaction finish.
        using var source = Open(sharedPath, SqliteOpenMode.ReadWrite);
        using var sourceLock = source.BeginTransaction();
        using var schema = source.CreateCommand();
        schema.Transaction = sourceLock;
        schema.CommandText = "PRAGMA user_version";
        var sharedVersion = Convert.ToInt32(schema.ExecuteScalar());
        if (sharedVersion is not (14 or 16) || !HasLegacyKnowledge(schema))
            throw new InvalidOperationException("Migration requires a legacy shared knowledge database.");
        var original = ReadCorpus(source, sourceLock);
        var baseline = KnowledgeEventReplay.Replay(original.Events);
        if (!DocumentHashes(baseline).SetEquals(original.Events.Select(e => e.Id)))
            throw new InvalidDataException("The seed events cannot reproduce the original corpus.");
        var backup = Path.Combine(Path.GetDirectoryName(main.DatabasePath)!, $"knowledge-recovery-{original.Fingerprint}.sqlite");
        if (!File.Exists(backup))
        {
            if (!migrate)
                throw new InvalidDataException("No recovery backup matches the current legacy corpus.");
            CreateRecoveryBackup(sharedPath, backup);
        }
        using (var copy = Open(backup, SqliteOpenMode.ReadOnly))
        {
            using var read = copy.BeginTransaction(deferred: true);
            if (ReadCorpus(copy, read).Fingerprint != original.Fingerprint)
                throw new InvalidDataException("The recovery backup differs from the legacy knowledge corpus.");
            using var integrity = copy.CreateCommand();
            integrity.Transaction = read;
            integrity.CommandText = "PRAGMA quick_check";
            if (!Equals(integrity.ExecuteScalar(), "ok"))
                throw new InvalidDataException("SQLite could not verify the recovery backup.");
        }

        var committed = KnowledgeGitEvents.ReadCommitted(main.Root);
        using var destination = Open(main.DatabasePath, SqliteOpenMode.ReadWrite);
        using var destinationLock = destination.BeginTransaction();
        using var context = Context(destination, destinationLock);
        if (migrate && !context.KnowledgeReviews.Any())
        {
            if (!context.KnowledgeDocuments.Any())
                Import(context, original, committed);
            else if (original.Reviews.Length != 0)
            {
                // Existing installations can pull and replay the baseline before migrating their private reviews.
                VerifyEvents(context, committed, original.Events);
                RestoreReviews(context, original.Reviews);
            }
        }

        var replay = VerifyEvents(context, committed, original.Events);
        var actual = ReadCorpus(destination, destinationLock);
        if (!DocumentHashes(replay).SetEquals(actual.Events.Select(e => e.Id))
            || !JsonSerializer.SerializeToUtf8Bytes(actual.Reviews).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(original.Reviews)))
            throw new InvalidDataException("The main knowledge projection or its local reviews differ from verified migration history.");
        using var unit = new Persistence.SqliteTransaction(context);
        var store = new SqliteKnowledgeCorpusStore(unit);
        store.SyncLocalSources(main.Root, verifyOnly: !migrate);
        if (registry.Main != main)
            throw new WorkspaceBranchException("The main workspace changed during migration.");
        if (cutover)
        {
            if (context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM knowledge_outbox").Single() != 0)
                throw new InvalidOperationException("Commit and acknowledge every pending knowledge event before cutover.");
            using var retire = source.CreateCommand();
            retire.Transaction = sourceLock;
            SqliteDatabase.RetireLegacyKnowledge(retire);
            sourceLock.Commit();
        }
        destinationLock.Commit();
        return new(backup, original.Fingerprint, original.Events.Length, original.Relationships, original.Reviews.Length);
    }

    private static bool HasLegacyKnowledge(SqliteCommand command)
    {
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'knowledge_documents'";
        return Convert.ToInt32(command.ExecuteScalar()) != 0;
    }

    private static HashSet<string> DocumentHashes(KnowledgeReplayResult replay) => replay.Documents.Values
        .Select(document => KnowledgeEventCodec.Encode(new KnowledgeEvent(document, [])).Id).ToHashSet(StringComparer.Ordinal);

    private static void Import(SqlitePersistenceContext context, Corpus original, IReadOnlyList<KnowledgeEventFile> committed)
    {
        var seeds = original.Events.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        if (committed.Any(e => !seeds.Contains(e.Id)) ||
            context.Database.SqlQueryRaw<long>("SELECT count(*) AS Value FROM knowledge_outbox").Single() != 0)
            throw new InvalidDataException("The main worktree already has unrelated knowledge events.");


        using var unit = new Persistence.SqliteTransaction(context);
        var store = new SqliteKnowledgeCorpusStore(unit);
        var replay = KnowledgeEventReplay.Replay(original.Events);
        var committedIds = committed.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var file in original.Events)
        {
            var state = replay.Documents[KnowledgeEventCodec.Decode(file).Document.Id];
            store.ProjectHistory(state.Id, [state]);
            var id = state.Id.ToString("D");
            context.Database.ExecuteSqlInterpolated($"INSERT INTO knowledge_event_heads(document_id,event_id) VALUES({id},{file.Id})");
            if (committedIds.Contains(file.Id))
                context.Database.ExecuteSqlInterpolated($"INSERT INTO knowledge_applied_events(document_id,event_id) VALUES({id},{file.Id})");
            else
                context.Database.ExecuteSqlInterpolated($"INSERT INTO knowledge_outbox(event_id,payload) VALUES({file.Id},{file.Bytes})");
        }
        foreach (var state in replay.Documents.Values)
            store.ProjectEdges(state);
        RestoreReviews(context, original.Reviews);
    }

    private static void RestoreReviews(SqlitePersistenceContext context, LocalReview[] reviews)
    {
        if (reviews.Length == 0) return;
        // Keep review identity and original order when local replay used the same sequence numbers.
        long next = Math.Max(reviews.Max(r => r.Change.Sequence),
            context.KnowledgeChanges.Select(c => (long?)c.Sequence).Max() ?? 0);
        foreach (var review in reviews)
        {
            long sequence = review.Change.Sequence;
            long unused = checked(++next);
            context.Database.ExecuteSqlInterpolated(
                $"UPDATE knowledge_changes SET sequence = {unused} WHERE sequence = {sequence}");
            context.KnowledgeChanges.Add(review.Change);
        }
        context.SaveChanges();
        foreach (var review in reviews)
            context.KnowledgeReviews.Add(review.Record);
        context.SaveChanges();
    }

    private static KnowledgeReplayResult VerifyEvents(SqlitePersistenceContext context, IReadOnlyList<KnowledgeEventFile> committed,
        KnowledgeEventFile[] expected)
    {
        var files = committed.ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var pending in context.Database.SqlQueryRaw<PendingEvent>(
                     "SELECT event_id AS Id, payload AS Bytes FROM knowledge_outbox"))
        {
            var file = new KnowledgeEventFile(pending.Id, pending.Bytes);
            KnowledgeEventCodec.Decode(file);
            files[file.Id] = file;
        }
        var replay = KnowledgeEventReplay.Replay(files.Values);
        var seeds = expected.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var heads = context.Database.SqlQueryRaw<EventHead>(
            "SELECT document_id AS DocumentId, event_id AS EventId FROM knowledge_event_heads").ToArray();
        // Every original row must have its exact baseline in history. Later commits can advance those roots.
        if (!seeds.IsSubsetOf(files.Keys) || heads.Length != replay.Documents.Count
            || replay.Leaves.Count != replay.Documents.Count
            || heads.Any(h => !Guid.TryParse(h.DocumentId, out var id) || !replay.Leaves.TryGetValue(id, out var leaves)
                || !leaves.Contains(h.EventId)))
            throw new InvalidDataException("Workspace event files, pending seeds, and projection heads do not match the baseline.");
        return replay;
    }

    private sealed record EventHead(string DocumentId, string EventId);
    private sealed record PendingEvent(string Id, byte[] Bytes);
    private sealed record LocalReview(KnowledgeReviewModel Record, KnowledgeChangeModel Change);
    private sealed record Corpus(KnowledgeEventFile[] Events, LocalReview[] Reviews, int Relationships, string Fingerprint);

    private static Corpus ReadCorpus(SqliteConnection db, DatabaseTransaction tx)
    {
        using var context = Context(db, tx);
        using var unit = new Persistence.SqliteTransaction(context);
        var store = new SqliteKnowledgeCorpusStore(unit);
        var ids = context.KnowledgeDocuments.AsNoTracking().Where(d => d.Owner == "concept")
            .OrderBy(d => d.Id).Select(d => d.Id).ToArray();
        const string explicitOrigin = nameof(KnowledgeRelationshipOrigin.AuthoredAssertion);
        var documents = ids.Select(id => store.ReadEventDocument(Guid.Parse(id)))
            .Select(doc => doc with { Relationships = doc.Relationships.Where(r => r.Edge.Origin == explicitOrigin).ToArray() })
            .ToArray();
        var seeds = documents.Select(d => KnowledgeEventCodec.Encode(new KnowledgeEvent(d, []))).ToArray();
        var edges = documents.Sum(d => d.Relationships.Count);
        if (context.KnowledgeEdges.Count(e => e.Origin == explicitOrigin) != edges)
            throw new InvalidDataException("An explicit legacy relationship has no durable source document.");
        var reviews = (from review in context.KnowledgeReviews.AsNoTracking()
                       join change in context.KnowledgeChanges.AsNoTracking() on review.ChangeSequence equals change.Sequence
                       orderby review.ChangeSequence
                       select new LocalReview(review, change)).ToArray();
        var evidence = JsonSerializer.SerializeToUtf8Bytes(new { Seeds = seeds.Select(s => s.Id), Reviews = reviews });
        return new(seeds, reviews, edges, Convert.ToHexStringLower(SHA256.HashData(evidence)));
    }

    private static SqlitePersistenceContext Context(SqliteConnection db, DatabaseTransaction tx)
    {
        var context = new SqlitePersistenceContext(new DbContextOptionsBuilder<SqlitePersistenceContext>().UseSqlite(db).Options);
        context.Database.UseTransaction(tx);
        return context;
    }

    public static void CreateRecoveryBackup(string path, string destination)
    {
        if (File.Exists(destination))
            throw new IOException($"The recovery destination already exists: {destination}");
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // SQLite online backup includes committed WAL pages while the shared service remains available.
            using (var reader = Open(path, SqliteOpenMode.ReadOnly))
            using (var copy = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                reader.BackupDatabase(copy);
                using var check = copy.CreateCommand();
                check.CommandText = "PRAGMA quick_check";
                if (!Equals(check.ExecuteScalar(), "ok"))
                    throw new InvalidDataException("SQLite could not verify the recovery backup.");
            }
            File.Move(temporary, destination);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }
}
