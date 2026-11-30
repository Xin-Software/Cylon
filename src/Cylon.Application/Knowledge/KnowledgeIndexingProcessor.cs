using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class KnowledgeIndexingProcessor(
    IKnowledgeIndexingJobStore jobStore,
    IKnowledgeEmbeddingService embeddingService)
{
    public async Task<Result<bool>> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        var claim = await jobStore.ClaimNextAsync(cancellationToken);
        if (claim.IsFailure)
            return claim.Error.ToFailureResult<bool>();
        if (claim.Value is null)
            return false.ToResult();

        var job = claim.Value;
        var embedding = await embeddingService.EmbedAsync(
            job.Markdown,
            KnowledgeEmbeddingPurpose.Document,
            cancellationToken);
        if (embedding.IsFailure)
        {
            var failure = await jobStore.FailAsync(
                job,
                "The local embedding service did not return a valid vector.",
                cancellationToken);
            return failure.IsFailure
                ? failure.Error.ToFailureResult<bool>()
                : embedding.Error.ToFailureResult<bool>();
        }

        var published = await jobStore.PublishAsync(
            job,
            embeddingService.Model,
            embedding.Value!,
            cancellationToken);
        return published.IsSuccess
            ? true.ToResult()
            : published.Error.ToFailureResult<bool>();
    }
}
