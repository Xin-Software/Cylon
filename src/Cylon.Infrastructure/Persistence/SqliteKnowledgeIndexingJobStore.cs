using System.Globalization;
using Cylon.Application;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Application.Knowledge;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteKnowledgeIndexingJobStore(SqliteTransaction transaction) : IKnowledgeIndexingJobStore
{
    private const int IndexingRecoveryBatchSize = 64;
    private const string AbandonedIndexingError = "Indexing retry limit reached after host interruption.";

    public Task<Result<KnowledgeIndexingJob?>> ClaimNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot be claimed inside a knowledge write.")
                .ToFailureResult<KnowledgeIndexingJob?>());

        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var claimTime = Format(DateTimeOffset.UtcNow);
        var abandonedJobs = context.KnowledgeIndexingJobs.AsNoTracking()
            .Where(job => job.State == "processing" && job.Attempts >= 3
                && job.StartedAt != null
                && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                    < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes"))
            .OrderBy(job => job.RequestedAt)
            .ThenBy(job => job.Id)
            .Select(job => new { job.Id, job.DocumentId })
            .Take(IndexingRecoveryBatchSize)
            .ToArray();
        var abandonedIds = abandonedJobs.Select(job => job.Id).ToArray();
        var abandonedDocumentIds = abandonedJobs
            .Select(job => job.DocumentId)
            .Distinct()
            .ToArray();
        if (abandonedIds.Length > 0)
        {
            context.KnowledgeDocuments
                .Where(document => abandonedDocumentIds.Contains(document.Id)
                    && context.KnowledgeIndexingJobs.Any(job =>
                        abandonedIds.Contains(job.Id)
                        && job.DocumentId == document.Id
                        && job.Revision == document.Revision
                        && job.ContentHash == document.ContentHash))
                .ExecuteUpdate(update => update.SetProperty(document => document.EmbeddingState, "failed"));

            context.KnowledgeIndexingJobs
                .Where(job => abandonedIds.Contains(job.Id))
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "failed")
                    .SetProperty(job => job.Error, AbandonedIndexingError)
                    .SetProperty(job => job.CompletedAt, claimTime));

            var changes = (
                from job in context.KnowledgeIndexingJobs.AsNoTracking()
                join document in context.KnowledgeDocuments.AsNoTracking()
                    on new { job.DocumentId, job.Revision }
                    equals new { DocumentId = document.Id, document.Revision }
                where abandonedIds.Contains(job.Id)
                select new KnowledgeChangeModel
                {
                    Operation = "index_failed",
                    Reference = document.Reference,
                    Revision = document.Revision,
                    ChangeKind = "indexing",
                    ChangedAt = claimTime
                })
                .ToArray();
            context.KnowledgeChanges.AddRange(changes);
            context.SaveChanges();
        }

        var candidateId = context.KnowledgeIndexingJobs
            .Where(job => (job.State == "pending" && job.Attempts < 3)
                || (job.State == "processing" && job.Attempts < 3
                    && job.StartedAt != null
                    && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                        < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes")))
            .OrderBy(job => job.RequestedAt)
            .ThenBy(job => job.Id)
            .Select(job => job.Id)
            .FirstOrDefault();
        if (candidateId is null)
        {
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var startedAt = Format(DateTimeOffset.UtcNow);
        var claimedCount = context.KnowledgeIndexingJobs
            .Where(job => job.Id == candidateId
                && ((job.State == "pending" && job.Attempts < 3)
                    || (job.State == "processing" && job.Attempts < 3
                        && job.StartedAt != null
                        && SqliteDatabaseFunctions.JulianDay(job.StartedAt)
                            < SqliteDatabaseFunctions.JulianDay("now", "-5 minutes"))))
            .ExecuteUpdate(update => update
                .SetProperty(job => job.State, "processing")
                .SetProperty(job => job.Attempts, job => job.Attempts + 1)
                .SetProperty(job => job.Error, (string?)null)
                .SetProperty(job => job.StartedAt, startedAt));
        if (claimedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var claimed = context.KnowledgeIndexingJobs.AsNoTracking()
            .Where(job => job.Id == candidateId)
            .Select(job => new
            {
                job.Id,
                job.DocumentId,
                job.Revision,
                job.Attempts,
                job.ContentHash
            })
            .Single();
        var documentContent = context.KnowledgeDocuments.AsNoTracking()
            .Where(document => document.Id == claimed.DocumentId
                && document.Revision == claimed.Revision
                && document.ContentHash == claimed.ContentHash)
            .Select(document => document.Markdown)
            .SingleOrDefault();
        if (documentContent is null)
        {
            context.KnowledgeIndexingJobs
                .Where(job => job.Id == claimed.Id && job.State == "processing"
                    && job.Attempts == claimed.Attempts)
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "stale")
                    .SetProperty(job => job.CompletedAt, Format(DateTimeOffset.UtcNow)));
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(document => document.Id == claimed.DocumentId
                && document.Revision == claimed.Revision
                && document.ContentHash == claimed.ContentHash)
            .ExecuteUpdate(update => update.SetProperty(document => document.EmbeddingState, "processing"));
        if (updatedDocumentCount != 1)
        {
            context.KnowledgeIndexingJobs
                .Where(job => job.Id == claimed.Id && job.State == "processing"
                    && job.Attempts == claimed.Attempts)
                .ExecuteUpdate(update => update
                    .SetProperty(job => job.State, "stale")
                    .SetProperty(job => job.CompletedAt, Format(DateTimeOffset.UtcNow)));
            databaseTransaction.Commit();
            return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(null));
        }

        databaseTransaction.Commit();
        return Task.FromResult(Result<KnowledgeIndexingJob?>.Success(new KnowledgeIndexingJob(
            Guid.Parse(claimed.Id),
            Guid.Parse(claimed.DocumentId),
            claimed.Revision,
            claimed.Attempts,
            claimed.ContentHash,
            documentContent)));
    }

    public Task<Result<Unit>> PublishAsync(
        KnowledgeIndexingJob job,
        string model,
        float[] vector,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (job is null || string.IsNullOrWhiteSpace(model) || vector.Length == 0
            || vector.Any(value => !float.IsFinite(value)))
            return Task.FromResult(Error.Validation("A valid knowledge vector publication is required.")
                .ToFailureResult<Unit>());
        try
        {
            _ = KnowledgeVectorSimilarity.ComputeCosineSimilarity(vector, vector);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(Error.Validation("A knowledge vector must have nonzero magnitude.")
                .ToFailureResult<Unit>());
        }
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot be published inside a knowledge write.")
                .ToFailureResult<Unit>());

        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var documentId = job.DocumentId.ToString("D");
        var document = context.KnowledgeDocuments.AsNoTracking()
            .SingleOrDefault(item => item.Id == documentId
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash);
        var isCurrentAttempt = context.KnowledgeIndexingJobs.AsNoTracking()
            .Any(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt);
        if (document is null || !isCurrentAttempt)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }

        var embedding = context.KnowledgeEmbeddings.Find(documentId, job.Revision, model);
        if (embedding is null)
        {
            embedding = new KnowledgeEmbeddingModel
            {
                DocumentId = documentId,
                Revision = job.Revision,
                Model = model,
                Dimensions = vector.Length,
                Vector = bytes,
                ContentHash = job.ContentHash,
                CreatedAt = Format(DateTimeOffset.UtcNow)
            };
            context.KnowledgeEmbeddings.Add(embedding);
        }
        else
        {
            embedding.Dimensions = vector.Length;
            embedding.Vector = bytes;
            embedding.ContentHash = job.ContentHash;
            embedding.CreatedAt = Format(DateTimeOffset.UtcNow);
        }

        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(item => item.Id == documentId
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash
                && context.KnowledgeIndexingJobs.Any(indexingJob =>
                    indexingJob.Id == job.Id.ToString("D")
                    && indexingJob.State == "processing"
                    && indexingJob.Attempts == job.Attempt))
            .ExecuteUpdate(update => update.SetProperty(item => item.EmbeddingState, "ready"));
        if (updatedDocumentCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge document changed during indexing.")
                .ToFailureResult<Unit>());
        }

        var completedAt = Format(DateTimeOffset.UtcNow);
        var completedCount = context.KnowledgeIndexingJobs
            .Where(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.State, "completed")
                .SetProperty(item => item.CompletedAt, completedAt));
        if (completedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }

        SetCorpusMeta(context, "embedding_model", model);
        SetCorpusMeta(
            context,
            "embedding_dimensions",
            vector.Length.ToString(CultureInfo.InvariantCulture));
        context.KnowledgeChanges.Add(new KnowledgeChangeModel
        {
            Operation = "indexed",
            Reference = document.Reference,
            Revision = document.Revision,
            ChangeKind = "indexing",
            ChangedAt = Format(DateTimeOffset.UtcNow)
        });
        context.SaveChanges();
        databaseTransaction.Commit();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    public Task<Result<Unit>> FailAsync(
        KnowledgeIndexingJob job,
        string error,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (job is null)
            return Task.FromResult(Error.Validation("A knowledge indexing job is required.")
                .ToFailureResult<Unit>());
        if (transaction.IsActive)
            return Task.FromResult(Error.Validation("Indexing jobs cannot fail inside a knowledge write.")
                .ToFailureResult<Unit>());
        var context = transaction.Context;
        using var indexingState = new IndexingTrackingScope(context);
        using var databaseTransaction = context.Database.BeginTransaction();
        var at = Format(DateTimeOffset.UtcNow);
        var failedCount = context.KnowledgeIndexingJobs
            .Where(item => item.Id == job.Id.ToString("D")
                && item.State == "processing"
                && item.Attempts == job.Attempt)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.State, job.Attempt >= 3 ? "failed" : "pending")
                .SetProperty(
                    item => item.Error,
                    string.IsNullOrWhiteSpace(error) ? "Embedding failed." : error)
                .SetProperty(item => item.CompletedAt, at));
        if (failedCount != 1)
        {
            databaseTransaction.Rollback();
            return Task.FromResult(new ConcurrencyError("The knowledge indexing claim is stale.")
                .ToFailureResult<Unit>());
        }
        var document = context.KnowledgeDocuments.AsNoTracking()
            .Where(item =>
                item.Id == job.DocumentId.ToString("D")
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash)
            .Select(item => new { item.Reference, item.Revision })
            .SingleOrDefault();
        var updatedDocumentCount = context.KnowledgeDocuments
            .Where(item =>
                item.Id == job.DocumentId.ToString("D")
                && item.Revision == job.Revision
                && item.ContentHash == job.ContentHash)
            .ExecuteUpdate(update => update
                .SetProperty(item => item.EmbeddingState, job.Attempt >= 3 ? "failed" : "pending"));
        if (updatedDocumentCount == 1 && document is not null)
        {
            context.KnowledgeChanges.Add(new KnowledgeChangeModel
            {
                Operation = job.Attempt >= 3 ? "index_failed" : "index_retry",
                Reference = document.Reference,
                Revision = document.Revision,
                ChangeKind = "indexing",
                ChangedAt = at
            });
            context.SaveChanges();
        }
        databaseTransaction.Commit();
        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }

    private static void SetCorpusMeta(SqlitePersistenceContext context, string key, string value)
    {
        var metadata = context.KnowledgeCorpusMetadata.Find(key);
        if (metadata is null)
            context.KnowledgeCorpusMetadata.Add(new KnowledgeCorpusMetaModel { Key = key, Value = value });
        else
            metadata.Value = value;
    }

    private static string Format(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private sealed class IndexingTrackingScope : IDisposable
    {
        private readonly SqlitePersistenceContext _context;

        public IndexingTrackingScope(SqlitePersistenceContext context)
        {
            _context = context;
            Clear();
        }

        public void Dispose() => Clear();

        private void Clear()
        {
            foreach (var entry in _context.ChangeTracker.Entries()
                .Where(entry => entry.Entity is KnowledgeIndexingJobModel
                    or KnowledgeEmbeddingModel
                    or KnowledgeDocumentModel
                    or KnowledgeCorpusMetaModel
                    or KnowledgeChangeModel)
                .ToArray())
                entry.State = EntityState.Detached;
        }
    }
}
