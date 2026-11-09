using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeDocumentHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>
{
    public Task<Result<KnowledgeDocumentReadModel>> HandleAsync(
        GetKnowledgeDocumentQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetAsync(
            query.Reference,
            query.Revision,
            query.FirstLine,
            query.LastLine,
            query.ContinuationToken,
            cancellationToken);
}
