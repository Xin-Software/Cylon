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
        _attribution = attribution ?? throw new ArgumentNullException(nameof(attribution));
        Now = now;
    }

    private readonly CallerAttribution? _attribution;

    public static MutationContext ForCaller(CallerAttribution attribution, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attribution);
        if (attribution.Source != AttributionSource.Caller
            || attribution.Kind is not (AttributionKind.Human or AttributionKind.Agent)
            || attribution.Label is not null && string.IsNullOrWhiteSpace(attribution.Label))
            throw new ArgumentException("A mutation context requires valid caller attribution.", nameof(attribution));

        return new MutationContext(attribution, now);
    }

    public Guid? LegacyActorId => _legacyActorId;
    public Guid ActorId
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

    public CallerAttribution? Attribution => _attribution;
    public DateTimeOffset Now { get; init; }
}
