using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeRelationshipHistoryHandler(IKnowledgeReader reader)
    : IQueryHandler<GetKnowledgeRelationshipHistoryQuery, KnowledgeRelationshipHistoryPage>
{
    public Task<Result<KnowledgeRelationshipHistoryPage>> HandleAsync(
        GetKnowledgeRelationshipHistoryQuery query,
        CancellationToken cancellationToken = default) =>
        reader.GetRelationshipHistoryAsync(query, cancellationToken);
}
