using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed record KnowledgeCorpusOptions(string BundlePath);

public sealed record KnowledgeImportBatch(
    KnowledgeImportDocument[] Documents,
    KnowledgeImportEdge[] Edges);

public sealed record KnowledgeImportDocument(
    string Reference,
    string Kind,
    string Markdown,
    string MetadataJson,
    string RawFrontmatter,
    string? ConceptType,
    string Lifecycle,
    string ContentHash,
    string Title,
    string Description,
    string Tags,
    string Owner = "concept",
    string? SourcePath = null);

public sealed record KnowledgeImportEdge(
    string FromReference,
    string ToReference,
    string Relation,
    string Origin,
    string Context,
    string? Location,
    string? Anchor,
    string? OriginalTarget,
    bool IsResolved);

public sealed record KnowledgeImportStoreResult(
    KnowledgeImportResponse Response,
    Event[] Events);

public interface IKnowledgeBundleReader
{
    Task<Result<KnowledgeImportBatch>> ReadAsync(
        string bundlePath,
        CancellationToken cancellationToken = default);

    Result<KnowledgeImportEdge[]> ProjectEdges(
        string bundlePath,
        KnowledgeImportDocument document,
        IReadOnlyCollection<string> knownReferences);
}

public interface IKnowledgeCorpusStore
{
    Task<Result<KnowledgeDocument?>> LoadForMutationAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> CreateAsync(
        KnowledgeDocument document,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentWriteResponse>> SaveAsync(
        KnowledgeDocument document,
        int expectedRevision,
        string operation,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeImportStoreResult>> ImportAsync(
        KnowledgeImportBatch batch,
        KnowledgeMutationContext context,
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
