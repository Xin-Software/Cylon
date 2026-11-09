using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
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
    string Tags);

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
    Task<Result<KnowledgeImportBatch>> ReadAsync(
        string bundlePath,
        CancellationToken cancellationToken = default);
}

public interface IKnowledgeCorpusStore
{
    Task<Result<KnowledgeImportResponse>> ImportAsync(
        KnowledgeImportBatch batch,
        KnowledgeMutationContext context,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentReadModel>> GetAsync(
        string reference,
        int? revision = null,
        int? firstLine = null,
        int? lastLine = null,
        CancellationToken cancellationToken = default);

    Task<Result<KnowledgeDocumentPage>> ListAsync(
        string? pathPrefix,
        int pageSize,
        string? continuationToken,
        CancellationToken cancellationToken = default);
}
