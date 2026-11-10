using Cylon.Domain.WorkActors;

namespace Cylon.Domain;

public sealed record MutationContext
{
    private WorkActorId? _legacyActorId;

    public MutationContext(WorkActorId actorId, DateTimeOffset now)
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

    public WorkActorId? LegacyActorId => _legacyActorId;
    public WorkActorId ActorId
    {
        get => _legacyActorId
            ?? throw new InvalidOperationException("Caller attribution does not contain a legacy actor ID.");
        init => _legacyActorId = value;
    }

    public CallerAttribution? Attribution { get; init; }
    public DateTimeOffset Now { get; init; }
}
