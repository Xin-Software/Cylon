namespace Cylon.Application.Contracts;

public sealed record MutationContext
{
    private Guid? _legacyActorId;

    public MutationContext(Guid actorId, DateTimeOffset now)
    {
        ActorId = actorId;
        Now = now;
    }

    private MutationContext(CallerAttribution attribution, DateTimeOffset now)
    {
        Attribution = attribution ?? throw new ArgumentNullException(nameof(attribution));
        Now = now;
    }

    public static MutationContext ForCaller(CallerAttribution attribution, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attribution);
        if (attribution.Source != AttributionSource.Caller)
            throw new ArgumentException("A caller mutation context requires caller attribution.", nameof(attribution));

        return new MutationContext(attribution, now);
    }

    public Guid? LegacyActorId => _legacyActorId;
    public Guid ActorId
    {
        get => _legacyActorId
            ?? throw new InvalidOperationException("Caller attribution does not contain a legacy actor ID.");
        init => _legacyActorId = value;
    }

    public CallerAttribution? Attribution { get; init; }
    public DateTimeOffset Now { get; init; }
}
