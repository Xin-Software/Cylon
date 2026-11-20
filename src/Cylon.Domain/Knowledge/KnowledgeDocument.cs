namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeDocumentId(Guid Value);

public sealed record KnowledgeDocumentSource(string Resource, string? CitationId, string? Title);

public sealed class KnowledgeDocument
{
    private KnowledgeDocument(
        KnowledgeDocumentId id,
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        string markdown,
        string title,
        string description,
        string[] tags,
        KnowledgeDocumentSource[] sources,
        string? conceptType,
        KnowledgeDocumentLifecycle lifecycle,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt)
    {
        Id = id;
        Reference = reference;
        Kind = kind;
        Markdown = markdown;
        Title = title;
        Description = description;
        Tags = Array.AsReadOnly(tags);
        Sources = Array.AsReadOnly(sources);
        ConceptType = conceptType;
        Lifecycle = lifecycle;
        Revision = revision;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public KnowledgeDocumentId Id { get; }
    public KnowledgeReference Reference { get; private set; }
    public KnowledgeDocumentKind Kind { get; }
    public string Markdown { get; private set; }
    public string Title { get; private set; }
    public string Description { get; private set; }
    public IReadOnlyList<string> Tags { get; private set; }
    public IReadOnlyList<KnowledgeDocumentSource> Sources { get; private set; }
    public string? ConceptType { get; private set; }
    public KnowledgeDocumentLifecycle Lifecycle { get; private set; }
    public int Revision { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? UpdatedAt { get; private set; }

    public static Result<KnowledgeDocument> New(
        KnowledgeDocumentId id,
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        string markdown,
        string title,
        string description,
        IReadOnlyList<string>? tags,
        IReadOnlyList<KnowledgeDocumentSource>? sources,
        string? conceptType,
        KnowledgeDocumentLifecycle lifecycle,
        int revision,
        DateTimeOffset createdAt,
        DateTimeOffset? updatedAt)
    {
        if (id.Value == Guid.Empty)
            return Error.Validation("A knowledge document ID must not be empty.")
                .ToFailureResult<KnowledgeDocument>();
        if (!reference.IsValidForDocumentKind(kind))
            return Error.Validation("A knowledge document reference must be valid for its kind.")
                .ToFailureResult<KnowledgeDocument>();
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(lifecycle))
            return Error.Validation("A knowledge document kind and lifecycle must be valid.")
                .ToFailureResult<KnowledgeDocument>();
        if (markdown is null || string.IsNullOrWhiteSpace(title) || description is null)
            return Error.Validation("Knowledge Markdown, title, and description are required.")
                .ToFailureResult<KnowledgeDocument>();
        if ((kind == KnowledgeDocumentKind.Concept && string.IsNullOrWhiteSpace(conceptType))
            || (conceptType is not null && string.IsNullOrWhiteSpace(conceptType)))
            return Error.Validation("A concept document must have a nonempty type.")
                .ToFailureResult<KnowledgeDocument>();
        if (kind != KnowledgeDocumentKind.Concept
            && ((tags?.Count ?? 0) > 0 || (sources?.Count ?? 0) > 0))
            return Error.Validation("Only concept documents can have tags and sources.")
                .ToFailureResult<KnowledgeDocument>();
        if (revision < 1)
            return Error.Validation("A knowledge document revision must be positive.")
                .ToFailureResult<KnowledgeDocument>();
        if (!IsUtcTime(createdAt) || (updatedAt.HasValue
                && (!IsUtcTime(updatedAt.Value) || updatedAt.Value < createdAt)))
            return Error.Validation("Knowledge document timestamps must be valid UTC times in order.")
                .ToFailureResult<KnowledgeDocument>();

        var tagsResult = CopyTags(tags);
        if (!tagsResult.IsSuccessGetValue(out var tagSnapshot))
            return tagsResult.Error.ToFailureResult<KnowledgeDocument>();
        var sourcesResult = CopySources(sources);
        if (!sourcesResult.IsSuccessGetValue(out var sourceSnapshot))
            return sourcesResult.Error.ToFailureResult<KnowledgeDocument>();

        return new KnowledgeDocument(
            id, reference, kind, markdown, title, description, tagSnapshot, sourceSnapshot,
            conceptType, lifecycle, revision, createdAt, updatedAt).ToResult();
    }

    internal void ApplyUpdate(
        string markdown,
        string title,
        string description,
        string[] tags,
        KnowledgeDocumentSource[] sources,
        string? conceptType,
        KnowledgeDocumentLifecycle lifecycle,
        int revision,
        DateTimeOffset updatedAt)
    {
        Markdown = markdown;
        Title = title;
        Description = description;
        Tags = Array.AsReadOnly(tags);
        Sources = Array.AsReadOnly(sources);
        ConceptType = conceptType;
        Lifecycle = lifecycle;
        Revision = revision;
        UpdatedAt = updatedAt;
    }

    internal void ApplyMove(KnowledgeReference reference, int revision, DateTimeOffset updatedAt)
    {
        Reference = reference;
        Revision = revision;
        UpdatedAt = updatedAt;
    }

    internal static Result<string[]> CopyTags(IReadOnlyList<string>? tags)
    {
        var copy = tags?.ToArray() ?? [];
        if (copy.Any(string.IsNullOrWhiteSpace)
            || copy.Distinct(StringComparer.Ordinal).Count() != copy.Length)
            return Error.Validation("Knowledge tags must be nonempty and unique.")
                .ToFailureResult<string[]>();
        return copy.ToResult();
    }

    internal static Result<KnowledgeDocumentSource[]> CopySources(
        IReadOnlyList<KnowledgeDocumentSource>? sources)
    {
        var copy = sources?.ToArray() ?? [];
        if (copy.Any(source => source is null
                || string.IsNullOrWhiteSpace(source.Resource)
                || (source.CitationId is not null && string.IsNullOrWhiteSpace(source.CitationId)))
            || copy.Select(source => source.Resource).Distinct(StringComparer.Ordinal).Count() != copy.Length)
            return Error.Validation("Knowledge sources must have nonempty resources and unique links.")
                .ToFailureResult<KnowledgeDocumentSource[]>();
        return copy.ToResult();
    }

    internal static bool IsUtcTime(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;
}
