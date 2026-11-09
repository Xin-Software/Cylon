using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeRelationshipHistoryHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeRelationshipHistoryQuery, KnowledgeRelationshipHistoryPage>
{
    public Task<Result<KnowledgeRelationshipHistoryPage>> HandleAsync(
        GetKnowledgeRelationshipHistoryQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetRelationshipHistoryAsync(query, cancellationToken);
}
