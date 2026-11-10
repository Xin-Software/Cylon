using System.Collections.ObjectModel;
using System.Text.Json;

namespace Cylon.Domain.Knowledge;

public static class KnowledgeDocumentOperations
{
    public static Result<(KnowledgeDocument, Event[])> Create(
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        string markdown,
        KnowledgeMutationContext context,
        string? conceptType = null,
        IReadOnlyDictionary<string, JsonElement>? metadata = null,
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
            metadata,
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
            document.Metadata,
            document.ConceptType,
            document.Lifecycle,
            context);

    public static Result<(KnowledgeDocument, Event[])> Update(
        this KnowledgeDocument document,
        int expectedRevision,
        string markdown,
        IReadOnlyDictionary<string, JsonElement>? metadata,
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
        if (markdown is null)
            return Error.Validation("Knowledge document Markdown is required.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();
        if (!Enum.IsDefined(lifecycle)
            || (document.Kind == KnowledgeDocumentKind.Concept && string.IsNullOrWhiteSpace(conceptType))
            || (conceptType is not null && string.IsNullOrWhiteSpace(conceptType)))
            return Error.Validation("A knowledge document lifecycle and type must be valid.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var metadataResult = KnowledgeMetadata.Copy(metadata);
        if (!metadataResult.IsSuccessGetValue(out var nextMetadata))
            return metadataResult.Error.ToFailureResult<(KnowledgeDocument, Event[])>();
        if (!string.Equals(markdown, document.Markdown, StringComparison.Ordinal))
            nextMetadata = WithoutVerification(nextMetadata);

        var changed = !string.Equals(markdown, document.Markdown, StringComparison.Ordinal)
            || !MetadataEquals(nextMetadata, document.Metadata)
            || !string.Equals(conceptType, document.ConceptType, StringComparison.Ordinal)
            || lifecycle != document.Lifecycle;
        if (!changed)
            return (document, Array.Empty<Event>()).ToResult();
        if (document.Revision == int.MaxValue)
            return Error.Validation("The knowledge document revision cannot be increased further.")
                .ToFailureResult<(KnowledgeDocument, Event[])>();

        var previousMarkdown = document.Markdown;
        var previousMetadata = document.Metadata;
        var previousConceptType = document.ConceptType;
        var previousLifecycle = document.Lifecycle;
        document.ApplyUpdate(
            markdown,
            nextMetadata,
            conceptType,
            lifecycle,
            document.Revision + 1,
            context.Now);

        Event[] events =
        [
            new KnowledgeDocumentUpdated(
                document,
                previousMarkdown,
                previousMetadata,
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
        document.ApplyMove(newReference, document.Revision + 1, context.Now);
        Event[] events = [new KnowledgeDocumentMoved(document, previousReference, context)];
        return (document, events).ToResult();
    }

    private static Error? ValidateContext(
        KnowledgeMutationContext context,
        KnowledgeDocument? document = null)
    {
        if (context is null
            || string.IsNullOrWhiteSpace(context.Actor)
            || (context.Attribution is not null
                && context.Attribution.Source != AttributionSource.Caller)
            || !KnowledgeDocument.IsUtcTime(context.Now))
            return Error.Validation("A knowledge mutation requires valid attribution and explicit UTC time.");
        if (document is not null && context.Now < (document.UpdatedAt ?? document.CreatedAt))
            return Error.Validation("Knowledge document mutation time cannot move backwards.");
        return null;
    }

    private static ReadOnlyDictionary<string, JsonElement> WithoutVerification(
        IReadOnlyDictionary<string, JsonElement> metadata)
    {
        var copy = metadata
            .Where(item => !string.Equals(item.Key, "verified", StringComparison.Ordinal))
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        if (copy.TryGetValue("rawFrontmatter", out var rawFrontmatter)
            && rawFrontmatter.ValueKind == JsonValueKind.String)
        {
            var value = rawFrontmatter.GetString()!;
            var lines = value.Split('\n')
                .Where(line => !line.TrimStart().StartsWith("verified:", StringComparison.Ordinal));
            copy["rawFrontmatter"] = JsonSerializer.SerializeToElement(string.Join('\n', lines));
        }
        return new ReadOnlyDictionary<string, JsonElement>(copy);
    }

    private static bool MetadataEquals(
        IReadOnlyDictionary<string, JsonElement> left,
        IReadOnlyDictionary<string, JsonElement> right) =>
        left.Count == right.Count
        && left.All(item => right.TryGetValue(item.Key, out var value)
            && string.Equals(item.Value.GetRawText(), value.GetRawText(), StringComparison.Ordinal));
}
