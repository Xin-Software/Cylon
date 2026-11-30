using FluentValidation;

namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeDocumentId(Guid Value);

public sealed record KnowledgeDocumentSource(string Resource, string? CitationId, string? Title);

public sealed class KnowledgeDocument : IAggregateRoot
{
    private static readonly StateValidator Validator = new();
    internal State CurrentState { get; private set; }

    private KnowledgeDocument(KnowledgeDocumentId id, State state)
    {
        Id = id;
        CurrentState = state;
    }

    public KnowledgeDocumentId Id { get; }
    public KnowledgeReference Reference => CurrentState.Reference;
    public KnowledgeDocumentKind Kind => CurrentState.Kind;
    public string Markdown => CurrentState.Markdown;
    public string Title => CurrentState.Title;
    public string Description => CurrentState.Description;
    public IReadOnlyList<string> Tags => CurrentState.Tags;
    public IReadOnlyList<KnowledgeDocumentSource> Sources => CurrentState.Sources;
    public string? ConceptType => CurrentState.ConceptType;
    public KnowledgeDocumentLifecycle Lifecycle => CurrentState.Lifecycle;
    public int Revision => CurrentState.Revision;
    public DateTimeOffset CreatedAt => CurrentState.CreatedAt;
    public DateTimeOffset? UpdatedAt => CurrentState.UpdatedAt;
    public KnowledgeDocumentOperations.RelationshipChange? PendingRelationshipChange =>
        CurrentState.RelationshipChange;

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

        var tagSnapshot = tags?.ToArray() ?? [];
        var sourceSnapshot = sources?.ToArray() ?? [];
        var state = new State(reference, kind, markdown, title, description, Array.AsReadOnly(tagSnapshot),
            Array.AsReadOnly(sourceSnapshot), conceptType, lifecycle, revision, createdAt, updatedAt);
        var validation = Validator.Validate(state).ToResult();
        return validation.IsFailure
            ? validation.Error.ToFailureResult<KnowledgeDocument>()
            : new KnowledgeDocument(id, state).ToResult();
    }

    internal Result<Unit> CommitState(State next)
    {
        var snapshot = next with
        {
            Tags = Array.AsReadOnly(next.Tags?.ToArray() ?? []),
            Sources = Array.AsReadOnly(next.Sources?.ToArray() ?? [])
        };
        var validation = new StateValidator(CurrentState).Validate(snapshot).ToResult();
        if (validation.IsFailure)
            return validation;

        CurrentState = snapshot;
        return Result<Unit>.Success();
    }

    internal readonly record struct State(
        KnowledgeReference Reference,
        KnowledgeDocumentKind Kind,
        string Markdown,
        string Title,
        string Description,
        IReadOnlyList<string> Tags,
        IReadOnlyList<KnowledgeDocumentSource> Sources,
        string? ConceptType,
        KnowledgeDocumentLifecycle Lifecycle,
        int Revision,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt,
        KnowledgeDocumentOperations.RelationshipChange? RelationshipChange = null);

    private sealed class StateValidator : AbstractValidator<State>
    {
        public StateValidator()
        {
            ClassLevelCascadeMode = CascadeMode.Stop;
            RuleFor(state => state).Must(state => state.Reference.IsValidForDocumentKind(state.Kind))
                .WithMessage("A knowledge document reference must be valid for its kind.");
            RuleFor(state => state).Must(state => Enum.IsDefined(state.Kind) && Enum.IsDefined(state.Lifecycle))
                .WithMessage("A knowledge document kind and lifecycle must be valid.");
            RuleFor(state => state).Must(state => state.Markdown is not null
                && !string.IsNullOrWhiteSpace(state.Title) && state.Description is not null)
                .WithMessage("Knowledge Markdown, title, and description are required.");
            RuleFor(state => state).Must(state => state.ConceptType is null
                ? state.Kind != KnowledgeDocumentKind.Concept : !string.IsNullOrWhiteSpace(state.ConceptType))
                .WithMessage("A concept document must have a nonempty type.");
            RuleFor(state => state).Must(state => state.Kind == KnowledgeDocumentKind.Concept
                || (state.Tags.Count == 0 && state.Sources.Count == 0))
                .WithMessage("Only concept documents can have tags and sources.");
            RuleFor(state => state.Revision).GreaterThan(0)
                .WithMessage("A knowledge document revision must be positive.");
            RuleFor(state => state).Must(state => IsUtcTime(state.CreatedAt)
                && (state.UpdatedAt is null || (IsUtcTime(state.UpdatedAt.Value) && state.UpdatedAt >= state.CreatedAt)))
                .WithMessage("Knowledge document timestamps must be valid UTC times in order.");
            RuleFor(state => state.Tags).Must(HasValidTags)
                .WithMessage("Knowledge tags must be nonempty and unique.");
            RuleFor(state => state.Sources).Must(HasValidSources)
                .WithMessage("Knowledge sources must have nonempty resources and unique links.");
        }

        public StateValidator(State current) : this()
        {
            RuleFor(state => state).Must(state => current.Kind != KnowledgeDocumentKind.Source
                && state.Kind == current.Kind && state.CreatedAt == current.CreatedAt
                && (long)state.Revision == (long)current.Revision + 1
                && state.UpdatedAt >= (current.UpdatedAt ?? current.CreatedAt))
                .WithMessage("A knowledge document change must preserve its kind and creation time and advance its revision.");
        }
    }

    internal static Result<string[]> CopyTags(IReadOnlyList<string>? tags)
    {
        var copy = tags?.ToArray() ?? [];
        if (!HasValidTags(copy))
            return Error.Validation("Knowledge tags must be nonempty and unique.")
                .ToFailureResult<string[]>();
        return copy.ToResult();
    }

    internal static Result<KnowledgeDocumentSource[]> CopySources(
        IReadOnlyList<KnowledgeDocumentSource>? sources)
    {
        var copy = sources?.ToArray() ?? [];
        if (!HasValidSources(copy))
            return Error.Validation("Knowledge sources must have nonempty resources and unique links.")
                .ToFailureResult<KnowledgeDocumentSource[]>();
        return copy.ToResult();
    }

    private static bool HasValidTags(IReadOnlyList<string>? tags) =>
        tags is not null && !tags.Any(string.IsNullOrWhiteSpace)
        && tags.Distinct(StringComparer.Ordinal).Count() == tags.Count;

    private static bool HasValidSources(IReadOnlyList<KnowledgeDocumentSource>? sources) =>
        sources is not null && !sources.Any(source => source is null
            || string.IsNullOrWhiteSpace(source.Resource)
            || (source.CitationId is not null && string.IsNullOrWhiteSpace(source.CitationId)))
        && sources.Select(source => source.Resource).Distinct(StringComparer.Ordinal).Count() == sources.Count;

    internal static bool IsUtcTime(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;
}
