using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class KnowledgeConceptRelationshipCommandHandler(
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork,
    IEventSink eventSink)
    : ICommandHandler<AddKnowledgeConceptRelationshipCommand, KnowledgeRelationshipReadModel>,
        ICommandHandler<RemoveKnowledgeConceptRelationshipCommand, KnowledgeDocumentWriteResponse>
{
    public Task<Result<KnowledgeRelationshipReadModel>> HandleAsync(
        AddKnowledgeConceptRelationshipCommand command,
        CancellationToken cancellationToken = default) =>
        HandleAsync(
            command.DocumentId,
            command.ExpectedRevision,
            command.TargetId,
            command.Relation,
            command.Context,
            added: true,
            corpusStore.AddRelationshipAsync,
            cancellationToken);

    public Task<Result<KnowledgeDocumentWriteResponse>> HandleAsync(
        RemoveKnowledgeConceptRelationshipCommand command,
        CancellationToken cancellationToken = default) =>
        HandleAsync(
            command.DocumentId,
            command.ExpectedRevision,
            command.TargetId,
            command.Relation,
            command.Context,
            added: false,
            corpusStore.RemoveRelationshipAsync,
            cancellationToken);

    private Task<Result<TResult>> HandleAsync<TResult>(
        Guid documentId,
        int expectedRevision,
        Guid targetId,
        string relation,
        MutationContext mutationContext,
        bool added,
        Func<KnowledgeDocument, int, Guid, string, string, CancellationToken, Task<Result<TResult>>> write,
        CancellationToken cancellationToken)
    {
        if (!KnowledgeCommandContext.TryCreate(mutationContext, out var context))
            return Task.FromResult(Error.Validation("A knowledge write requires valid caller attribution or a legacy actor and UTC time.")
                .ToFailureResult<TResult>());
        if (documentId == Guid.Empty || targetId == Guid.Empty || string.IsNullOrWhiteSpace(relation))
            return Task.FromResult(Error.Validation("A relationship requires source and target IDs and a nonempty relation.")
                .ToFailureResult<TResult>());

        return unitOfWork.ExecuteAsync(async ct =>
        {
            var sourceResult = await corpusStore.LoadForMutationAsync(documentId, ct);
            if (!sourceResult.IsSuccessGetValue(out var source))
                return sourceResult.Error.ToFailureResult<TResult>();
            if (source is null || source.Kind != KnowledgeDocumentKind.Concept)
                return Error.NotFound("Knowledge concept", documentId.ToString("D"))
                    .ToFailureResult<TResult>();

            var targetResult = await corpusStore.LoadForMutationAsync(targetId, ct);
            if (!targetResult.IsSuccessGetValue(out var target))
                return targetResult.Error.ToFailureResult<TResult>();
            if (target is null || target.Kind != KnowledgeDocumentKind.Concept)
                return Error.NotFound("Knowledge concept", targetId.ToString("D"))
                    .ToFailureResult<TResult>();

            var change = source.ChangeRelationship(
                expectedRevision,
                target.Reference,
                relation,
                added,
                context);
            if (!change.IsSuccessGetValue(out var changed))
                return change.Error.ToFailureResult<TResult>();

            var result = await write(
                changed.Item1,
                expectedRevision,
                targetId,
                relation,
                context.Actor,
                ct);
            if (result.IsSuccess)
                eventSink.AddRange(changed.Item2);
            return result;
        }, cancellationToken);
    }
}
