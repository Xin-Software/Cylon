using Cylon.Application.Contracts.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class ListKnowledgeReviewQueueHandler(IKnowledgeCorpusStore corpusStore)
    : IQueryHandler<ListKnowledgeReviewQueueQuery, KnowledgeReviewQueuePage>
{
    public Task<Result<KnowledgeReviewQueuePage>> HandleAsync(
        ListKnowledgeReviewQueueQuery query,
        CancellationToken cancellationToken = default) =>
        corpusStore.ListReviewQueueAsync(query.PageSize, query.ContinuationToken, cancellationToken);
}

public sealed class RecordKnowledgeReviewHandler(
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork)
    : ICommandHandler<RecordKnowledgeReviewCommand, KnowledgeReviewRecord>
{
    public Task<Result<KnowledgeReviewRecord>> HandleAsync(
        RecordKnowledgeReviewCommand command,
        CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            if (!KnowledgeCommandContext.TryCreate(command.Context, out var context)
                || context.Attribution is null)
                return Error.Validation("A knowledge review requires valid caller attribution and UTC time.")
                    .ToFailureResult<KnowledgeReviewRecord>();
            if (command.DocumentId == Guid.Empty
                || command.ExpectedRevision < 1
                || !Enum.IsDefined(command.Outcome)
                || string.IsNullOrWhiteSpace(command.Summary)
                || command.Findings is null
                || command.Findings.Any(finding => finding is null
                    || string.IsNullOrWhiteSpace(finding.Claim)
                    || string.IsNullOrWhiteSpace(finding.Assessment)
                    || string.IsNullOrWhiteSpace(finding.Evidence)))
                return Error.Validation("A review requires a document, revision, outcome, summary, and complete findings.")
                    .ToFailureResult<KnowledgeReviewRecord>();
            return await corpusStore.RecordReviewAsync(command, ct);
        }, cancellationToken);
}
