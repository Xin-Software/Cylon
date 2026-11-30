using Cylon.Application.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Tests.Application.Knowledge;

public sealed class KnowledgeIndexingProcessorTests
{
    [Fact]
    public async Task ProcessNext_EmbedsAndPublishesTheClaimedRevision()
    {
        var job = new KnowledgeIndexingJob(Guid.NewGuid(), Guid.NewGuid(), 2, 1, "hash", "markdown");
        var store = new FakeJobStore(job);
        var embedding = new FakeEmbeddingService([0.25f, -0.5f]);
        var processor = new KnowledgeIndexingProcessor(store, embedding);

        var result = await processor.ProcessNextAsync();

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
        Assert.Equal(job, store.PublishedJob);
        Assert.Equal("test-model", store.PublishedModel);
        Assert.Equal([0.25f, -0.5f], store.PublishedVector!);
        Assert.Equal(KnowledgeEmbeddingPurpose.Document, embedding.Purpose);
    }

    [Fact]
    public async Task ProcessNext_RecordsEmbeddingFailureAndReturnsFailure()
    {
        var job = new KnowledgeIndexingJob(Guid.NewGuid(), Guid.NewGuid(), 1, 1, "hash", "markdown");
        var store = new FakeJobStore(job);
        var embedding = new FakeEmbeddingService(null);
        var processor = new KnowledgeIndexingProcessor(store, embedding);

        var result = await processor.ProcessNextAsync();

        Assert.True(result.IsFailure);
        Assert.Equal(job, store.FailedJob);
        Assert.NotNull(store.Failure);
        Assert.Null(store.PublishedJob);
    }

    private sealed class FakeEmbeddingService(float[]? vector) : IKnowledgeEmbeddingService
    {
        public string Model => "test-model";
        public KnowledgeEmbeddingPurpose? Purpose { get; private set; }

        public Task<Result<float[]>> EmbedAsync(
            string text,
            KnowledgeEmbeddingPurpose purpose,
            CancellationToken cancellationToken = default)
        {
            Purpose = purpose;
            return Task.FromResult(vector is null
                ? Error.System("Unavailable").ToFailureResult<float[]>()
                : vector.ToResult());
        }
    }

    private sealed class FakeJobStore(KnowledgeIndexingJob? job) : IKnowledgeIndexingJobStore
    {
        public KnowledgeIndexingJob? PublishedJob { get; private set; }
        public string? PublishedModel { get; private set; }
        public float[]? PublishedVector { get; private set; }
        public KnowledgeIndexingJob? FailedJob { get; private set; }
        public string? Failure { get; private set; }

        public Task<Result<KnowledgeIndexingJob?>> ClaimNextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<KnowledgeIndexingJob?>.Success(job));

        public Task<Result<Unit>> PublishAsync(
            KnowledgeIndexingJob value,
            string model,
            float[] vector,
            CancellationToken cancellationToken = default)
        {
            PublishedJob = value;
            PublishedModel = model;
            PublishedVector = vector;
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }

        public Task<Result<Unit>> FailAsync(
            KnowledgeIndexingJob value,
            string error,
            CancellationToken cancellationToken = default)
        {
            FailedJob = value;
            Failure = error;
            return Task.FromResult(Result<Unit>.Success(Unit.Value));
        }
    }
}
