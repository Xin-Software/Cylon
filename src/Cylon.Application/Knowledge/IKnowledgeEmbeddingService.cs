using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public enum KnowledgeEmbeddingPurpose
{
    Document,
    Query
}

public interface IKnowledgeEmbeddingService
{
    Task<Result<float[]>> EmbedAsync(
        string text,
        KnowledgeEmbeddingPurpose purpose,
        CancellationToken cancellationToken = default);
}
