using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeHistoryHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>
{
    public Task<Result<KnowledgeRevisionPage>> HandleAsync(
        GetKnowledgeHistoryQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetHistoryAsync(query.Reference, cancellationToken);
}
