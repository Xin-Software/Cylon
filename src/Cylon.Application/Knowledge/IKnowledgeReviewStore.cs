using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public interface IKnowledgeReviewStore
{
    Task<Result<KnowledgeReviewRecord>> RecordReviewAsync(
        RecordKnowledgeReviewCommand command,
        CancellationToken cancellationToken = default);
}
