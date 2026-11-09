using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class SearchKnowledgeHandler(
    IKnowledgeCorpusStore corpusStore,
    IKnowledgeEmbeddingService? embeddingService = null)
    : IQueryHandler<SearchKnowledgeQuery, KnowledgeSearchResponse>
{
    public async Task<Result<KnowledgeSearchResponse>> HandleAsync(
        SearchKnowledgeQuery query,
        CancellationToken cancellationToken = default)
    {
        if (query.Mode is not (KnowledgeSearchMode.Semantic or KnowledgeSearchMode.Hybrid))
            return await corpusStore.SearchAsync(
                query,
                embeddingModel: embeddingService?.Model,
                cancellationToken: cancellationToken);
        if (embeddingService is null)
            return Error.System("Semantic knowledge retrieval is not configured.")
                .ToFailureResult<KnowledgeSearchResponse>();

        var embedding = await embeddingService.EmbedAsync(
            query.Text,
            KnowledgeEmbeddingPurpose.Query,
            cancellationToken);
        if (embedding.IsFailure)
            return embedding.Error.ToFailureResult<KnowledgeSearchResponse>();

        return await corpusStore.SearchAsync(
            query,
            embedding.Value,
            embeddingService.Model,
            cancellationToken);
    }
}
