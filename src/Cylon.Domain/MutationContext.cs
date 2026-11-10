using Cylon.Domain.WorkActors;

namespace Cylon.Domain;

public sealed record MutationContext
{
    private WorkActorId? _legacyActorId;
    private CallerAttribution? _attribution;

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
        init
        {
            if (_attribution is not null)
                throw new ArgumentException("A mutation context cannot contain caller attribution and a legacy actor ID.");

            _legacyActorId = value;
        }
    }

    public CallerAttribution? Attribution
    {
        get => _attribution;
        init
        {
            if (value is not null && _legacyActorId.HasValue)
                throw new ArgumentException("A mutation context cannot contain caller attribution and a legacy actor ID.");

            _attribution = value;
        }
    }

    public DateTimeOffset Now { get; init; }
}
