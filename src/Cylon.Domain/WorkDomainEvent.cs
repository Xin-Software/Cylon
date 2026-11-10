using Cylon.Domain.WorkActors;

namespace Cylon.Domain;

public abstract record WorkDomainEvent : Event
{
    protected WorkDomainEvent(
        Guid aggregateId,
        string aggregateType,
        WorkActorId actorId,
        int version,
        DateTimeOffset occurredAtUtc)
    {
        AggregateId = aggregateId;
        AggregateType = aggregateType;
        LegacyActorId = actorId;
        Version = version;
        OccurredAtUtc = occurredAtUtc;
    }

    protected WorkDomainEvent(
        Guid aggregateId,
        string aggregateType,
        CallerAttribution attribution,
        int version,
        DateTimeOffset occurredAtUtc)
    {
        AggregateId = aggregateId;
        AggregateType = aggregateType;
        Attribution = attribution ?? throw new ArgumentNullException(nameof(attribution));
        Version = version;
        OccurredAtUtc = occurredAtUtc;
    }

    public Guid AggregateId { get; }
    public string AggregateType { get; }
    public WorkActorId? LegacyActorId { get; }
    public WorkActorId ActorId => LegacyActorId
        ?? throw new InvalidOperationException("Caller attribution does not contain a legacy actor ID.");
    public CallerAttribution? Attribution { get; }
    public int Version { get; }
}
