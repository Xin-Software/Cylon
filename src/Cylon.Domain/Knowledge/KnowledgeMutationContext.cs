namespace Cylon.Domain.Knowledge;

public sealed record KnowledgeMutationContext
{
    public KnowledgeMutationContext(string actor, DateTimeOffset now)
        : this(actor, null, now)
    {
    }

    private KnowledgeMutationContext(string actor, CallerAttribution? attribution, DateTimeOffset now)
    {
        Actor = actor;
        Attribution = attribution;
        Now = now;
    }

    public string Actor { get; init; }
    public CallerAttribution? Attribution { get; init; }
    public DateTimeOffset Now { get; init; }

    public static KnowledgeMutationContext FromMutationContext(MutationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new KnowledgeMutationContext(
            context.LegacyActorId?.Value.ToString("D") ?? "unknown",
            context.Attribution,
            context.Now);
    }
}
