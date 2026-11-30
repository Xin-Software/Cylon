using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgePathHandler(IKnowledgeReader reader)
    : IQueryHandler<GetKnowledgePathQuery, KnowledgePathResponse>
{
    public Task<Result<KnowledgePathResponse>> HandleAsync(
        GetKnowledgePathQuery query,
        CancellationToken cancellationToken = default) =>
        reader.GetPathAsync(query, cancellationToken);
}
