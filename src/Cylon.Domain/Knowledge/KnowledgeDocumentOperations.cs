namespace Cylon.Domain.Knowledge;

public static class KnowledgeDocumentOperations
{
    public static Result<(KnowledgeDocument, Event[])> Create(
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        string markdown,
        KnowledgeMutationContext context,
        string? title = null,
        string description = "",
        string? conceptType = null,
        IReadOnlyList<string>? tags = null,
        IReadOnlyList<KnowledgeDocumentSource>? sources = null,
        KnowledgeDocumentLifecycle lifecycle = KnowledgeDocumentLifecycle.Stable)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (kind == KnowledgeDocumentKind.Source)
            return Error.Validation("Repository source documents are read-only projections.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var createResult = KnowledgeDocument.New(
            new KnowledgeDocumentId(GuidFactory.New()),
            reference,
            kind,
            markdown,
            title ?? reference.ToString(),
            description,
            tags,
            sources,
            conceptType,
            lifecycle,
            revision: 1,
            createdAt: context.Now,
            updatedAt: null);
        if (!createResult.IsSuccessGetValue(out var document))
            return createResult.Error.ToFailureResult<(KnowledgeDocument, Event[])>();

        Event[] events = [new KnowledgeDocumentCreated(document, context)];
        return (document, events).ToResult();
    }

    public static Result<(KnowledgeDocument, Event[])> Update(
        this KnowledgeDocument document,
        int expectedRevision,
        string markdown,
        KnowledgeMutationContext context) =>
        Update(
            document,
            expectedRevision,
            markdown,
            document.Title,
            document.Description,
            document.Tags,
            document.Sources,
            document.ConceptType,
            document.Lifecycle,
            context);

    public static Result<(KnowledgeDocument, Event[])> Update(
        this KnowledgeDocument document,
        int expectedRevision,
        string markdown,
        string title,
        string description,
        IReadOnlyList<string>? tags,
        IReadOnlyList<KnowledgeDocumentSource>? sources,
        string? conceptType,
        KnowledgeDocumentLifecycle lifecycle,
        KnowledgeMutationContext context)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (expectedRevision != document.Revision)
            return new ConcurrencyError(
                    $"Knowledge document revision conflict: expected {expectedRevision}, current {document.Revision}.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        contextError = ValidateContext(context, document);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Kind == KnowledgeDocumentKind.Source)
            return Error.Validation("Repository source documents are read-only projections.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (markdown is null || string.IsNullOrWhiteSpace(title) || description is null)
            return Error.Validation("Knowledge Markdown, title, and description are required.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (!Enum.IsDefined(lifecycle)
            || (document.Kind == KnowledgeDocumentKind.Concept && string.IsNullOrWhiteSpace(conceptType))
            || (conceptType is not null && string.IsNullOrWhiteSpace(conceptType)))
            return Error.Validation("A knowledge document lifecycle and type must be valid.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var tagsResult = KnowledgeDocument.CopyTags(tags);
        if (!tagsResult.IsSuccessGetValue(out var nextTags))
            return tagsResult.Error.ToFailureResult<(KnowledgeDocument, Event[])>();
        var sourcesResult = KnowledgeDocument.CopySources(sources);
        if (!sourcesResult.IsSuccessGetValue(out var nextSources))
            return sourcesResult.Error.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Kind != KnowledgeDocumentKind.Concept
            && (nextTags.Length > 0 || nextSources.Length > 0))
            return Error.Validation("Only concept documents can have tags and sources.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var changed = !string.Equals(markdown, document.Markdown, StringComparison.Ordinal)
            || !string.Equals(title, document.Title, StringComparison.Ordinal)
            || !string.Equals(description, document.Description, StringComparison.Ordinal)
            || !nextTags.SequenceEqual(document.Tags, StringComparer.Ordinal)
            || !nextSources.SequenceEqual(document.Sources)
            || !string.Equals(conceptType, document.ConceptType, StringComparison.Ordinal)
            || lifecycle != document.Lifecycle;
        if (!changed)
            return (document, Array.Empty<Event>()).ToResult();
        if (document.Revision == int.MaxValue)
            return Error.Validation("The knowledge document revision cannot be increased further.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var previousMarkdown = document.Markdown;
        var previousTitle = document.Title;
        var previousDescription = document.Description;
        var previousTags = document.Tags.ToArray();
        var previousSources = document.Sources.ToArray();
        var previousConceptType = document.ConceptType;
        var previousLifecycle = document.Lifecycle;
        var commit = document.CommitState(document.CurrentState with
        {
            Markdown = markdown,
            Title = title,
            Description = description,
            Tags = nextTags,
            Sources = nextSources,
            ConceptType = conceptType,
            Lifecycle = lifecycle,
            Revision = document.Revision + 1,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(KnowledgeDocument, Event[])>();

        Event[] events =
        [
            new KnowledgeDocumentUpdated(
                document,
                previousMarkdown,
                previousTitle,
                previousDescription,
                previousTags,
                previousSources,
                previousConceptType,
                previousLifecycle,
                context)
        ];
        return (document, events).ToResult();
    }

    public static Result<(KnowledgeDocument, Event[])> Move(
        this KnowledgeDocument document,
        int expectedRevision,
        KnowledgeReference newReference,
        KnowledgeMutationContext context)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (expectedRevision != document.Revision)
            return new ConcurrencyError(
                    $"Knowledge document revision conflict: expected {expectedRevision}, current {document.Revision}.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        contextError = ValidateContext(context, document);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Kind == KnowledgeDocumentKind.Source)
            return Error.Validation("Repository source documents are read-only projections.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (!newReference.IsValidForDocumentKind(document.Kind))
            return Error.Validation("The new knowledge reference is invalid for this document kind.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Reference == newReference)
            return (document, Array.Empty<Event>()).ToResult();
        if (document.Revision == int.MaxValue)
            return Error.Validation("The knowledge document revision cannot be increased further.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var previousReference = document.Reference;
        var commit = document.CommitState(document.CurrentState with
        {
            Reference = newReference,
            Revision = document.Revision + 1,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(KnowledgeDocument, Event[])>();

        Event[] events = [new KnowledgeDocumentMoved(document, previousReference, context)];
        return (document, events).ToResult();
    }

    public static Result<(KnowledgeDocument, Event[])> ChangeRelationship(
        this KnowledgeDocument document,
        int expectedRevision,
        KnowledgeReference target,
        string relation,
        bool added,
        KnowledgeMutationContext context)
    {
        var contextError = ValidateContext(context);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (expectedRevision != document.Revision)
            return new ConcurrencyError(
                    $"Knowledge document revision conflict: expected {expectedRevision}, current {document.Revision}.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        contextError = ValidateContext(context, document);
        if (contextError is not null)
            return contextError.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Kind != KnowledgeDocumentKind.Concept
            || target.Kind != KnowledgeReferenceKind.Concept
            || !target.IsValid
            || target == document.Reference
            || string.IsNullOrWhiteSpace(relation))
            return Error.Validation("A concept relationship requires a distinct concept target and nonempty relation.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (document.Revision == int.MaxValue)
            return Error.Validation("The knowledge document revision cannot be increased further.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var commit = document.CommitState(document.CurrentState with
        {
            Revision = document.Revision + 1,
            UpdatedAt = context.Now
        });
        if (commit.IsFailure)
            return commit.Error.ToFailureResult<(KnowledgeDocument, Event[])>();
        Event[] events = [new KnowledgeDocumentRelationshipChanged(document, target, relation, added, context)];
        return (document, events).ToResult();
    }

    private static Error? ValidateContext(
        KnowledgeMutationContext context,
        KnowledgeDocument? document = null)
    {
        if (context is null || !context.IsValid)
            return Error.Validation("A knowledge mutation requires valid attribution and explicit UTC time.");
        if (document is not null && context.Now < (document.UpdatedAt ?? document.CreatedAt))
            return Error.Validation("Knowledge document mutation time cannot move backwards.");
        return null;
    }

}
