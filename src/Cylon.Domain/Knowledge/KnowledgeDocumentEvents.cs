using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cylon.Domain.Knowledge;

public abstract record KnowledgeDomainEvent : Event
{
    protected KnowledgeDomainEvent(
        KnowledgeDocumentId documentId,
        KnowledgeReference reference,
        MutationContext context,
        int revision)
    {
        DocumentId = documentId;
        Reference = reference;
        Actor = context.LegacyActorId?.Value.ToString();
        Attribution = context.Attribution;
        Revision = revision;
        OccurredAtUtc = context.Now;
    }

    protected KnowledgeDomainEvent(
        KnowledgeDocumentId documentId,
        KnowledgeReference reference,
        string actor,
        int revision,
        DateTimeOffset occurredAtUtc)
    {
        DocumentId = documentId;
        Reference = reference;
        Actor = actor;
        Revision = revision;
        OccurredAtUtc = occurredAtUtc;
    }

    protected KnowledgeDomainEvent(
        KnowledgeDocumentId documentId,
        KnowledgeReference reference,
        KnowledgeMutationContext context,
        int revision)
    {
        DocumentId = documentId;
        Reference = reference;
        Actor = context.Attribution is null ? context.Actor : null;
        Attribution = context.Attribution;
        Revision = revision;
        OccurredAtUtc = context.Now;
    }

    public KnowledgeDocumentId DocumentId { get; }
    public KnowledgeReference Reference { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Actor { get; }
    public int Revision { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallerAttribution? Attribution { get; }
}

public sealed record KnowledgeDocumentCreated : KnowledgeDomainEvent
{
    public KnowledgeDocumentCreated(KnowledgeDocument document, MutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        Kind = document.Kind;
        Markdown = document.Markdown;
        Metadata = CopyMetadata(document.Metadata);
        ConceptType = document.ConceptType;
        Lifecycle = document.Lifecycle;
        CreatedAt = document.CreatedAt;
    }

    public KnowledgeDocumentCreated(KnowledgeDocument document, KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        Kind = document.Kind;
        Markdown = document.Markdown;
        Metadata = CopyMetadata(document.Metadata);
        ConceptType = document.ConceptType;
        Lifecycle = document.Lifecycle;
        CreatedAt = document.CreatedAt;
    }

    public KnowledgeDocumentKind Kind { get; }
    public string Markdown { get; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; }
    public string? ConceptType { get; }
    public KnowledgeDocumentLifecycle Lifecycle { get; }
    public DateTimeOffset CreatedAt { get; }

    private static ReadOnlyDictionary<string, JsonElement> CopyMetadata(
        IReadOnlyDictionary<string, JsonElement> metadata) =>
        KnowledgeMetadata.Copy(metadata).ToValueOrThrow();
}

public sealed record KnowledgeDocumentUpdated : KnowledgeDomainEvent
{
    public KnowledgeDocumentUpdated(
        KnowledgeDocument document,
        string previousMarkdown,
        IReadOnlyDictionary<string, JsonElement> previousMetadata,
        string? previousConceptType,
        KnowledgeDocumentLifecycle previousLifecycle,
        MutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousRevision = document.Revision - 1;
        PreviousMarkdown = previousMarkdown;
        Markdown = document.Markdown;
        PreviousMetadata = CopyMetadata(previousMetadata);
        Metadata = CopyMetadata(document.Metadata);
        PreviousConceptType = previousConceptType;
        ConceptType = document.ConceptType;
        PreviousLifecycle = previousLifecycle;
        Lifecycle = document.Lifecycle;
    }

    public KnowledgeDocumentUpdated(
        KnowledgeDocument document,
        string previousMarkdown,
        IReadOnlyDictionary<string, JsonElement> previousMetadata,
        string? previousConceptType,
        KnowledgeDocumentLifecycle previousLifecycle,
        KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousRevision = document.Revision - 1;
        PreviousMarkdown = previousMarkdown;
        Markdown = document.Markdown;
        PreviousMetadata = CopyMetadata(previousMetadata);
        Metadata = CopyMetadata(document.Metadata);
        PreviousConceptType = previousConceptType;
        ConceptType = document.ConceptType;
        PreviousLifecycle = previousLifecycle;
        Lifecycle = document.Lifecycle;
    }

    public int PreviousRevision { get; }
    public string PreviousMarkdown { get; }
    public string Markdown { get; }
    public IReadOnlyDictionary<string, JsonElement> PreviousMetadata { get; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; }
    public string? PreviousConceptType { get; }
    public string? ConceptType { get; }
    public KnowledgeDocumentLifecycle PreviousLifecycle { get; }
    public KnowledgeDocumentLifecycle Lifecycle { get; }

    private static ReadOnlyDictionary<string, JsonElement> CopyMetadata(
        IReadOnlyDictionary<string, JsonElement> metadata) =>
        KnowledgeMetadata.Copy(metadata).ToValueOrThrow();
}

public sealed record KnowledgeDocumentMoved : KnowledgeDomainEvent
{
    public KnowledgeDocumentMoved(
        KnowledgeDocument document,
        KnowledgeReference previousReference,
        MutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousReference = previousReference;
    }

    public KnowledgeDocumentMoved(
        KnowledgeDocument document,
        KnowledgeReference previousReference,
        KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousReference = previousReference;
    }

    public KnowledgeReference PreviousReference { get; }
}

public sealed record KnowledgeDocumentImported : KnowledgeDomainEvent
{
    public KnowledgeDocumentImported(
        Guid documentId,
        KnowledgeReference reference,
        int revision,
        string operation,
        string contentHash,
        KnowledgeMutationContext context)
        : base(new KnowledgeDocumentId(documentId), reference, context, revision)
    {
        Operation = operation;
        ContentHash = contentHash;
    }

    public string Operation { get; }
    public string ContentHash { get; }
}
