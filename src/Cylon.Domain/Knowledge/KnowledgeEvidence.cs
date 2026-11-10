namespace Cylon.Domain.Knowledge;

public readonly record struct KnowledgeTextLocation
{
    private KnowledgeTextLocation(int firstLine, int lastLine)
    {
        FirstLine = firstLine;
        LastLine = lastLine;
    }

    public int FirstLine { get; }
    public int LastLine { get; }
    internal bool IsValid => FirstLine > 0 && LastLine >= FirstLine;

    public static Result<KnowledgeTextLocation> New(int firstLine, int lastLine) =>
        firstLine > 0 && lastLine >= firstLine
            ? new KnowledgeTextLocation(firstLine, lastLine).ToResult()
            : Error.Validation("Knowledge text locations require positive, ordered inclusive line numbers.")
                .ToFailureResult<KnowledgeTextLocation>();
}

public sealed record KnowledgeEvidence
{
    private KnowledgeEvidence(
        KnowledgeReference document, int revision, string context,
        string? anchor, KnowledgeTextLocation? location, string? originalTarget)
    {
        Document = document;
        Revision = revision;
        Context = context;
        Anchor = anchor;
        Location = location;
        OriginalTarget = originalTarget;
    }

    public KnowledgeReference Document { get; }
    public int Revision { get; }
    public string Context { get; }
    public string? Anchor { get; }
    public KnowledgeTextLocation? Location { get; }
    public string? OriginalTarget { get; }

    public static Result<KnowledgeEvidence> New(
        KnowledgeReference document,
        int revision,
        string context,
        string? anchor = null,
        KnowledgeTextLocation? location = null,
        string? originalTarget = null)
    {
        if (!document.IsValid || document.Kind == KnowledgeReferenceKind.ExternalResource)
            return Error.Validation("Knowledge evidence must reference a bundle or repository source document.")
                .ToFailureResult<KnowledgeEvidence>();
        if (revision < 1 || string.IsNullOrWhiteSpace(context))
            return Error.Validation("Knowledge evidence requires a positive document revision and supporting context.")
                .ToFailureResult<KnowledgeEvidence>();
        if ((anchor is null && location is null)
            || (anchor is not null && string.IsNullOrWhiteSpace(anchor))
            || (location.HasValue && !location.Value.IsValid))
            return Error.Validation("Knowledge evidence requires a nonempty anchor or valid text location.")
                .ToFailureResult<KnowledgeEvidence>();

        return new KnowledgeEvidence(document, revision, context, anchor, location, originalTarget).ToResult();
    }
}

internal static class KnowledgeAssertionValidation
{
    public static Error? Context(KnowledgeMutationContext context, DateTimeOffset? previousTime = null)
    {
        if (context is null || string.IsNullOrWhiteSpace(context.Actor)
            || (context.Attribution is not null
                && context.Attribution.Source != AttributionSource.Caller)
            || !KnowledgeDocument.IsUtcTime(context.Now))
            return Error.Validation("A knowledge mutation requires a nonempty actor and explicit UTC time.");
        if (previousTime.HasValue && context.Now < previousTime.Value)
            return Error.Validation("Knowledge assertion mutation time cannot move backwards.");
        return null;
    }

    public static bool Times(int revision, DateTimeOffset createdAt, DateTimeOffset? updatedAt) =>
        revision > 0 && KnowledgeDocument.IsUtcTime(createdAt)
        && (!updatedAt.HasValue
            || (KnowledgeDocument.IsUtcTime(updatedAt.Value) && updatedAt.Value >= createdAt));
}
