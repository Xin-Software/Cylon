using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class GetKnowledgeRelationshipsHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>
{
    public Task<Result<KnowledgeRelationshipPage>> HandleAsync(
        GetKnowledgeRelationshipsQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.GetRelationshipsAsync(query, cancellationToken);
}
