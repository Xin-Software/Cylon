using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeSharedSourcesHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeSharedSourcesQuery, KnowledgeSharedSourcePage>
{
    public Task<Result<KnowledgeSharedSourcePage>> HandleAsync(
        GetKnowledgeSharedSourcesQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetSharedSourcesAsync(query, cancellationToken);
}
