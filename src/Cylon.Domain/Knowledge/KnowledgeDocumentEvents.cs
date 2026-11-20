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
        Title = document.Title;
        Description = document.Description;
        Tags = Array.AsReadOnly(document.Tags.ToArray());
        Sources = Array.AsReadOnly(document.Sources.ToArray());
        ConceptType = document.ConceptType;
        Lifecycle = document.Lifecycle;
        CreatedAt = document.CreatedAt;
    }

    public KnowledgeDocumentCreated(KnowledgeDocument document, KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        Kind = document.Kind;
        Markdown = document.Markdown;
        Title = document.Title;
        Description = document.Description;
        Tags = Array.AsReadOnly(document.Tags.ToArray());
        Sources = Array.AsReadOnly(document.Sources.ToArray());
        ConceptType = document.ConceptType;
        Lifecycle = document.Lifecycle;
        CreatedAt = document.CreatedAt;
    }

    public KnowledgeDocumentKind Kind { get; }
    public string Markdown { get; }
    public string Title { get; }
    public string Description { get; }
    public IReadOnlyList<string> Tags { get; }
    public IReadOnlyList<KnowledgeDocumentSource> Sources { get; }
    public string? ConceptType { get; }
    public KnowledgeDocumentLifecycle Lifecycle { get; }
    public DateTimeOffset CreatedAt { get; }
}

public sealed record KnowledgeDocumentUpdated : KnowledgeDomainEvent
{
    public KnowledgeDocumentUpdated(
        KnowledgeDocument document,
        string previousMarkdown,
        string previousTitle,
        string previousDescription,
        IReadOnlyList<string> previousTags,
        IReadOnlyList<KnowledgeDocumentSource> previousSources,
        string? previousConceptType,
        KnowledgeDocumentLifecycle previousLifecycle,
        MutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousRevision = document.Revision - 1;
        PreviousMarkdown = previousMarkdown;
        Markdown = document.Markdown;
        PreviousTitle = previousTitle;
        Title = document.Title;
        PreviousDescription = previousDescription;
        Description = document.Description;
        PreviousTags = Array.AsReadOnly(previousTags.ToArray());
        Tags = Array.AsReadOnly(document.Tags.ToArray());
        PreviousSources = Array.AsReadOnly(previousSources.ToArray());
        Sources = Array.AsReadOnly(document.Sources.ToArray());
        PreviousConceptType = previousConceptType;
        ConceptType = document.ConceptType;
        PreviousLifecycle = previousLifecycle;
        Lifecycle = document.Lifecycle;
    }

    public KnowledgeDocumentUpdated(
        KnowledgeDocument document,
        string previousMarkdown,
        string previousTitle,
        string previousDescription,
        IReadOnlyList<string> previousTags,
        IReadOnlyList<KnowledgeDocumentSource> previousSources,
        string? previousConceptType,
        KnowledgeDocumentLifecycle previousLifecycle,
        KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousRevision = document.Revision - 1;
        PreviousMarkdown = previousMarkdown;
        Markdown = document.Markdown;
        PreviousTitle = previousTitle;
        Title = document.Title;
        PreviousDescription = previousDescription;
        Description = document.Description;
        PreviousTags = Array.AsReadOnly(previousTags.ToArray());
        Tags = Array.AsReadOnly(document.Tags.ToArray());
        PreviousSources = Array.AsReadOnly(previousSources.ToArray());
        Sources = Array.AsReadOnly(document.Sources.ToArray());
        PreviousConceptType = previousConceptType;
        ConceptType = document.ConceptType;
        PreviousLifecycle = previousLifecycle;
        Lifecycle = document.Lifecycle;
    }

    public int PreviousRevision { get; }
    public string PreviousMarkdown { get; }
    public string Markdown { get; }
    public string PreviousTitle { get; }
    public string Title { get; }
    public string PreviousDescription { get; }
    public string Description { get; }
    public IReadOnlyList<string> PreviousTags { get; }
    public IReadOnlyList<string> Tags { get; }
    public IReadOnlyList<KnowledgeDocumentSource> PreviousSources { get; }
    public IReadOnlyList<KnowledgeDocumentSource> Sources { get; }
    public string? PreviousConceptType { get; }
    public string? ConceptType { get; }
    public KnowledgeDocumentLifecycle PreviousLifecycle { get; }
    public KnowledgeDocumentLifecycle Lifecycle { get; }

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

public sealed record KnowledgeDocumentRelationshipChanged : KnowledgeDomainEvent
{
    public KnowledgeDocumentRelationshipChanged(
        KnowledgeDocument document,
        KnowledgeReference target,
        string relation,
        bool added,
        KnowledgeMutationContext context)
        : base(document.Id, document.Reference, context, document.Revision)
    {
        PreviousRevision = document.Revision - 1;
        Target = target;
        Relation = relation;
        Operation = added ? "relationship_added" : "relationship_removed";
    }

    public int PreviousRevision { get; }
    public KnowledgeReference Target { get; }
    public string Relation { get; }
    public string Operation { get; }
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
