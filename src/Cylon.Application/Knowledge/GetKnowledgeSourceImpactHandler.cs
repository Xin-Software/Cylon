using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeSourceImpactHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeSourceImpactQuery, KnowledgeSourceImpactResponse>
{
    public Task<Result<KnowledgeSourceImpactResponse>> HandleAsync(
        GetKnowledgeSourceImpactQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetSourceImpactAsync(query, cancellationToken);
}
