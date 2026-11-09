using System.Collections.ObjectModel;
using System.Text.Json;

namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeDocumentId(Guid Value);

public sealed class KnowledgeDocument
{
    private ReadOnlyDictionary<string, JsonElement> _metadata;

    private KnowledgeDocument(
        KnowledgeDocumentId id,
        KnowledgeReference reference,
        KnowledgeDocumentKind kind,
        string markdown,
        ReadOnlyDictionary<string, JsonElement> metadata,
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
        _metadata = metadata;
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
    public IReadOnlyDictionary<string, JsonElement> Metadata => _metadata;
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
        IReadOnlyDictionary<string, JsonElement>? metadata,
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
        if (markdown is null)
            return Error.Validation("Knowledge document Markdown is required.")
                .ToFailureResult<KnowledgeDocument>();
        if ((kind == KnowledgeDocumentKind.Concept && string.IsNullOrWhiteSpace(conceptType))
            || (conceptType is not null && string.IsNullOrWhiteSpace(conceptType)))
            return Error.Validation("A concept document must have a nonempty type.")
                .ToFailureResult<KnowledgeDocument>();
        if (revision < 1)
            return Error.Validation("A knowledge document revision must be positive.")
                .ToFailureResult<KnowledgeDocument>();
        if (!IsUtcTime(createdAt) || (updatedAt.HasValue
                && (!IsUtcTime(updatedAt.Value) || updatedAt.Value < createdAt)))
            return Error.Validation("Knowledge document timestamps must be valid UTC times in order.")
                .ToFailureResult<KnowledgeDocument>();

        var metadataResult = KnowledgeMetadata.Copy(metadata);
        if (!metadataResult.IsSuccessGetValue(out var metadataSnapshot))
            return metadataResult.Error.ToFailureResult<KnowledgeDocument>();

        return new KnowledgeDocument(
            id, reference, kind, markdown, metadataSnapshot, conceptType, lifecycle, revision, createdAt, updatedAt)
            .ToResult();
    }

    internal void ApplyUpdate(
        string markdown,
        ReadOnlyDictionary<string, JsonElement> metadata,
        string? conceptType,
        KnowledgeDocumentLifecycle lifecycle,
        int revision,
        DateTimeOffset updatedAt)
    {
        Markdown = markdown;
        _metadata = metadata;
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

    internal static bool IsUtcTime(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;
}

internal static class KnowledgeMetadata
{
    public static Result<ReadOnlyDictionary<string, JsonElement>> Copy(
        IReadOnlyDictionary<string, JsonElement>? metadata)
    {
        var copy = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        if (metadata is not null)
        {
            foreach (var (key, value) in metadata)
            {
                if (value.ValueKind == JsonValueKind.Undefined)
                    return Error.Validation("Knowledge metadata values must contain valid JSON.")
                        .ToFailureResult<ReadOnlyDictionary<string, JsonElement>>();

                copy.Add(key, value.Clone());
            }
        }

        return new ReadOnlyDictionary<string, JsonElement>(copy).ToResult();
    }
}
