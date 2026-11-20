using Cylon.Application.Contracts.Knowledge;
using Cylon.Domain.Knowledge;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Knowledge;

public sealed class CreateKnowledgeConceptHandler(
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork,
    IEventSink eventSink)
    : ICommandHandler<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>
{
    public Task<Result<KnowledgeDocumentWriteResponse>> HandleAsync(
        CreateKnowledgeConceptCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
            return Task.FromResult(Error.Validation("A knowledge write requires valid caller attribution or a legacy actor and UTC time.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (!Enum.IsDefined(command.Lifecycle))
            return Task.FromResult(Error.Validation("The knowledge lifecycle is invalid.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (!TryConceptReference(command.Reference, out var reference))
            return Task.FromResult(Error.Validation("A concept reference is required.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        if (command.Sources.Any(source => source is null))
            return Task.FromResult(Error.Validation("Knowledge sources must have nonempty resources and unique links.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());
        var relationships = command.Relationships ?? [];
        if (!AreValidRelationships(relationships))
            return Task.FromResult(Error.Validation("Knowledge relationships require existing target IDs, nonempty relations, and unique target-relation pairs.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        var creation = KnowledgeDocumentOperations.Create(
            reference,
            KnowledgeDocumentKind.Concept,
            command.Markdown,
            context,
            command.Title,
            command.Description,
            command.ConceptType,
            command.Tags,
            command.Sources.Select(ToDomainSource).ToArray(),
            (KnowledgeDocumentLifecycle)command.Lifecycle);
        if (!creation.IsSuccessGetValue(out var created))
            return Task.FromResult(creation.Error.ToFailureResult<KnowledgeDocumentWriteResponse>());

        var (document, events) = created;
        if (relationships.Any(relationship => relationship.TargetId == document.Id.Value))
            return Task.FromResult(Error.Validation("A concept cannot relate to itself.")
                .ToFailureResult<KnowledgeDocumentWriteResponse>());

        return unitOfWork.ExecuteAsync(async ct =>
        {
            var result = await corpusStore.CreateAsync(document, context.Actor, relationships, ct);
            if (result.IsSuccess)
                eventSink.AddRange(events);
            return result;
        }, cancellationToken);
    }

    private static bool AreValidRelationships(IReadOnlyList<KnowledgeConceptRelationship>? relationships)
    {
        if (relationships is null)
            return false;
        var pairs = new HashSet<(Guid TargetId, string Relation)>();
        foreach (var relationship in relationships)
        {
            if (relationship is null
                || relationship.TargetId == Guid.Empty
                || string.IsNullOrWhiteSpace(relationship.Relation)
                || !pairs.Add((relationship.TargetId, relationship.Relation)))
                return false;
        }
        return true;
    }

    private static bool TryConceptReference(string value, out KnowledgeReference reference)
    {
        reference = default;
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("concept:", StringComparison.Ordinal))
            return false;
        var parsed = KnowledgeReference.Concept(value["concept:".Length..]);
        if (!parsed.IsSuccessGetValue(out reference))
            return false;
        return true;
    }

    private static KnowledgeDocumentSource ToDomainSource(KnowledgeSourceLink source) =>
        new(source.Resource, source.CitationId, source.Title);
}

public sealed class UpdateKnowledgeConceptHandler(
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork,
    IEventSink eventSink)
    : ICommandHandler<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>
{
    public Task<Result<KnowledgeDocumentWriteResponse>> HandleAsync(
        UpdateKnowledgeConceptCommand command,
        CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
                return Error.Validation("A knowledge write requires valid caller attribution or a legacy actor and UTC time.")
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();
            if (command.Sources.Any(source => source is null))
                return Error.Validation("Knowledge sources must have nonempty resources and unique links.")
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();
            var loaded = await corpusStore.LoadForMutationAsync(command.DocumentId, ct);
            if (!loaded.IsSuccessGetValue(out var document))
                return loaded.Error.ToFailureResult<KnowledgeDocumentWriteResponse>();
            if (document is null)
                return Error.NotFound("Knowledge document", command.DocumentId.ToString("D"))
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();

            var update = document.Update(
                command.ExpectedRevision,
                command.Markdown,
                command.Title,
                command.Description,
                command.Tags,
                command.Sources.Select(ToDomainSource).ToArray(),
                command.ConceptType,
                (KnowledgeDocumentLifecycle)command.Lifecycle,
                context);
            if (!update.IsSuccessGetValue(out var changed))
                return update.Error.ToFailureResult<KnowledgeDocumentWriteResponse>();

            var saved = await corpusStore.SaveAsync(
                changed.Item1,
                command.ExpectedRevision,
                "updated",
                context.Actor,
                ct);
            if (saved.IsSuccess)
                eventSink.AddRange(changed.Item2);
            return saved;
        }, cancellationToken);

    private static KnowledgeDocumentSource ToDomainSource(KnowledgeSourceLink source) =>
        new(source.Resource, source.CitationId, source.Title);
}

public sealed class MoveKnowledgeConceptHandler(
    IKnowledgeCorpusStore corpusStore,
    IUnitOfWork unitOfWork,
    IEventSink eventSink)
    : ICommandHandler<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>
{
    public Task<Result<KnowledgeDocumentWriteResponse>> HandleAsync(
        MoveKnowledgeConceptCommand command,
        CancellationToken cancellationToken = default) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            if (!KnowledgeCommandContext.TryCreate(command.Context, out var context))
                return Error.Validation("A knowledge write requires valid caller attribution or a legacy actor and UTC time.")
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();
            if (string.IsNullOrWhiteSpace(command.NewReference)
                || !command.NewReference.StartsWith("concept:", StringComparison.Ordinal))
                return Error.Validation("A concept reference is required.")
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();
            var parsed = KnowledgeReference.Concept(command.NewReference["concept:".Length..]);
            if (!parsed.IsSuccessGetValue(out var newReference))
                return parsed.Error.ToFailureResult<KnowledgeDocumentWriteResponse>();

            var loaded = await corpusStore.LoadForMutationAsync(command.DocumentId, ct);
            if (!loaded.IsSuccessGetValue(out var document))
                return loaded.Error.ToFailureResult<KnowledgeDocumentWriteResponse>();
            if (document is null)
                return Error.NotFound("Knowledge document", command.DocumentId.ToString("D"))
                    .ToFailureResult<KnowledgeDocumentWriteResponse>();

            var move = document.Move(command.ExpectedRevision, newReference, context);
            if (!move.IsSuccessGetValue(out var changed))
                return move.Error.ToFailureResult<KnowledgeDocumentWriteResponse>();

            var saved = await corpusStore.SaveAsync(
                changed.Item1,
                command.ExpectedRevision,
                "moved",
                context.Actor,
                ct);
            if (saved.IsSuccess)
                eventSink.AddRange(changed.Item2);
            return saved;
        }, cancellationToken);
}

internal static class KnowledgeCommandContext
{
    public static bool TryCreate(
        Cylon.Application.Contracts.MutationContext? value,
        out KnowledgeMutationContext context)
    {
        context = null!;
        if (value is null || value.Now == default || value.Now.Offset != TimeSpan.Zero)
            return false;

        Cylon.Domain.MutationContext domainContext;
        try
        {
            domainContext = ContractMappings.ToDomain(value);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (domainContext.LegacyActorId is { Value: var actorId } && actorId == Guid.Empty)
            return false;
        if (domainContext.LegacyActorId is null && domainContext.Attribution is null)
            return false;

        context = KnowledgeMutationContext.FromMutationContext(domainContext);
        return true;
    }
}
