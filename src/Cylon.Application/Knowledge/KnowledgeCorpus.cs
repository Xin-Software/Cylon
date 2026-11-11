using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed record KnowledgeCorpusOptions(string BundlePath);

public sealed record KnowledgeImportOptions
{
    public int MaxRequestBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxContentBytes { get; init; } = 10 * 1024 * 1024;
    public int MaxDocumentBytes { get; init; } = 1024 * 1024;
    public int MaxDocuments { get; init; } = 1000;
    public int MaxPathBytes { get; init; } = 512;
    public long MaxPendingBytes { get; init; } = 50 * 1024 * 1024;
    public TimeSpan PreviewLifetime { get; init; } = TimeSpan.FromHours(24);
}

public sealed record ParsedKnowledgeBundle(
    string BundleRoot,
    string Fingerprint,
    long ContentBytes,
    KnowledgeImportBatch Batch);

public sealed record KnowledgeImportCapacityError() : Error("The pending knowledge import capacity is exhausted.");

public interface IKnowledgeImportStore
{
    Task<Result<KnowledgeImportPreview>> PreviewAsync(
        Guid submissionId, ParsedKnowledgeBundle bundle, DateTimeOffset now,
        KnowledgeImportOptions options, CancellationToken cancellationToken);

    Task<Result<KnowledgeImportPreview>> ReadPreviewAsync(
        Guid submissionId, DateTimeOffset now, CancellationToken cancellationToken);

    Task<Result<KnowledgeImportPreview>> ApplyPreviewAsync(
        Guid submissionId, KnowledgeMutationContext context, CancellationToken cancellationToken);
}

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

public interface IKnowledgeBundleReader
{
    Result<ParsedKnowledgeBundle> Parse(KnowledgeBundleSubmission submission, KnowledgeImportOptions options);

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

    Task<Result<KnowledgeImportResponse>> ImportAsync(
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
