using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public interface IKnowledgeReader
{
    Task<Result<KnowledgeDocumentReadModel>> GetAsync(
        string reference,
        int? revision = null,
        int? firstLine = null,
        int? lastLine = null,
        string? continuationToken = null,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentPage>> ListAsync(
        string? pathPrefix,
        string? sourcePath,
        string? tag,
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeReviewQueuePage>> ListReviewQueueAsync(
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeSearchResponse>> SearchAsync(
        SearchKnowledgeQuery query,
        float[]? queryVector = null,
        string? embeddingModel = null,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeRelationshipPage>> GetRelationshipsAsync(
        GetKnowledgeRelationshipsQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeRelationshipHistoryPage>> GetRelationshipHistoryAsync(
        GetKnowledgeRelationshipHistoryQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeSourceImpactResponse>> GetSourceImpactAsync(
        GetKnowledgeSourceImpactQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgePathResponse>> GetPathAsync(
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeSharedSourcePage>> GetSharedSourcesAsync(
        GetKnowledgeSharedSourcesQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeRevisionPage>> GetHistoryAsync(
        string reference,
        CancellationToken cancellationToken = default);
}
