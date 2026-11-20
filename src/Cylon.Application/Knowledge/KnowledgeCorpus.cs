using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public interface IKnowledgeCorpusStore
{
    Task<Result<KnowledgeDocument?>> LoadForMutationAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> CreateAsync(
        KnowledgeDocument document,
        string actor,
        IReadOnlyList<KnowledgeConceptRelationship> relationships,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string operation,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeRelationshipReadModel>> AddRelationshipAsync(
        KnowledgeDocument document,
        int expectedRevision,
        Guid targetId,
        string relation,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> RemoveRelationshipAsync(
        KnowledgeDocument document,
        int expectedRevision,
        Guid targetId,
        string relation,
        string actor,
        CancellationToken cancellationToken = default);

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

    Task<Result<KnowledgeReviewRecord>> RecordReviewAsync(
        RecordKnowledgeReviewCommand command,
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

public sealed record KnowledgeIndexingJob(
    Guid Id,
    Guid DocumentId,
    int Revision,
    int Attempt,
    string ContentHash,
    string Markdown);

public interface IKnowledgeIndexingJobStore
{
    Task<Result<KnowledgeIndexingJob?>> ClaimNextAsync(CancellationToken cancellationToken = default);

    Task<Result<Unit>> PublishAsync(
        KnowledgeIndexingJob job,
        string model,
        float[] vector,
        CancellationToken cancellationToken = default);

    Task<Result<Unit>> FailAsync(
        KnowledgeIndexingJob job,
        string error,
        CancellationToken cancellationToken = default);
}
