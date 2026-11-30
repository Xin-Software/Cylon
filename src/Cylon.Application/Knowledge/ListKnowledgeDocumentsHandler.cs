using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class ListKnowledgeDocumentsHandler(IKnowledgeReader reader)
    : IQueryHandler<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>
{
    public Task<Result<KnowledgeDocumentPage>> HandleAsync(
        ListKnowledgeDocumentsQuery query,
        CancellationToken cancellationToken = default) =>
        reader.ListAsync(
            query.PathPrefix,
            query.SourcePath,
            query.Tag,
            query.PageSize,
            query.ContinuationToken,
            cancellationToken);
}
