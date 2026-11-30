using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public interface IKnowledgeCorpusStore
{
    Task<Result<KnowledgeDocument?>> LoadAsync(
        KnowledgeDocumentId documentId,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> AddAsync(
        KnowledgeDocument document,
        string actor,
        IReadOnlyList<KnowledgeDocumentOperations.RelationshipChange> relationships,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentSaveResult>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string actor,
        CancellationToken cancellationToken = default);
}

public sealed record KnowledgeDocumentSaveResult(
    KnowledgeDocumentWriteResponse Document,
    KnowledgeRelationshipReadModel? AddedRelationship);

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
