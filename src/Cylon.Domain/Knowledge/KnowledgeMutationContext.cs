namespace Cylon.Domain.Knowledge;

public sealed record KnowledgeMutationContext
{
    public KnowledgeMutationContext(string actor, DateTimeOffset now)
    {
        Actor = actor;
        Now = now;
    }

    private KnowledgeMutationContext(CallerAttribution attribution, DateTimeOffset now)
    {
        Actor = "unknown";
        Attribution = attribution;
        Now = now;
    }

    public string Actor { get; }
    public CallerAttribution? Attribution { get; }
    public DateTimeOffset Now { get; }

    public KnowledgeMutationContext WithNow(DateTimeOffset now) => Attribution is null
        ? new KnowledgeMutationContext(Actor, now)
        : new KnowledgeMutationContext(Attribution, now);

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Actor)
        && KnowledgeDocument.IsUtcTime(Now)
        && (Attribution is null
            || (Actor == "unknown"
                && Attribution.Source == AttributionSource.Caller
                && Attribution.Kind is AttributionKind.Human or AttributionKind.Agent
                && (Attribution.Label is null || !string.IsNullOrWhiteSpace(Attribution.Label))));

    public static KnowledgeMutationContext FromMutationContext(MutationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Attribution is not null)
        {
            if (context.Attribution.Source != AttributionSource.Caller
                || context.Attribution.Kind is not (AttributionKind.Human or AttributionKind.Agent)
                || (context.Attribution.Label is not null && string.IsNullOrWhiteSpace(context.Attribution.Label)))
                throw new ArgumentException("A knowledge caller context requires valid caller attribution.", nameof(context));

            return new KnowledgeMutationContext(context.Attribution, context.Now);
        }

        return new KnowledgeMutationContext(
            context.LegacyActorId?.Value.ToString("D") ?? "unknown",
            context.Now);
    }
}
