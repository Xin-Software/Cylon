using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgePathHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgePathQuery, KnowledgePathResponse>
{
    public Task<Result<KnowledgePathResponse>> HandleAsync(
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetPathAsync(query, cancellationToken);
}
