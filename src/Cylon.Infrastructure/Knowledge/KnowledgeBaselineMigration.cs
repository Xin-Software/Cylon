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

    private static KnowledgeMigrationResult Process(KnowledgeWorkspaceRegistry registry, Guid workspaceId, string sharedPath, bool migrate)
    {
        var main = registry.Main;
        if (main is null || main.Id != workspaceId)
            throw new InvalidOperationException("Run knowledge migration in the registered main worktree.");

        // Reserve the old writer until the comparison and destination transaction finish.
        using var source = Open(sharedPath, SqliteOpenMode.ReadWrite);
        using var sourceLock = source.BeginTransaction();
        var original = ReadCorpus(source, sourceLock);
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

        if (ReadCorpus(destination, destinationLock).Fingerprint != original.Fingerprint)
            throw new InvalidDataException("The main knowledge projection differs from the legacy corpus. The original database remains available.");

        VerifyEvents(context, committed, original.Events);
        using var unit = new Persistence.SqliteTransaction(context);
        var store = new SqliteKnowledgeCorpusStore(unit);
        store.SyncLocalSources(main.Root, verifyOnly: !migrate);
        if (registry.Main != main)
            throw new WorkspaceBranchException("The main workspace changed during migration.");
        destinationLock.Commit();
        return new(backup, original.Fingerprint, original.Events.Length, original.Relationships, original.Reviews.Length);
    }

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

    private static void VerifyEvents(SqlitePersistenceContext context, IReadOnlyList<KnowledgeEventFile> committed,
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
        if (!seeds.SetEquals(files.Keys) || heads.Length != seeds.Count || replay.Documents.Count != seeds.Count
            || heads.Any(h => !Guid.TryParse(h.DocumentId, out var id) || !replay.Leaves.TryGetValue(id, out var leaves)
                || !leaves.Contains(h.EventId)))
            throw new InvalidDataException("Workspace event files, pending seeds, and projection heads do not match the baseline.");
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
