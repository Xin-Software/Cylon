using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class ListKnowledgeDocumentsHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>
{
    public Task<Result<KnowledgeDocumentPage>> HandleAsync(
        ListKnowledgeDocumentsQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.ListAsync(
            query.PathPrefix,
            query.SourcePath,
            query.Tag,
            query.PageSize,
            query.ContinuationToken,
            cancellationToken);
}
