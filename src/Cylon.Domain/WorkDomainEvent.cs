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
        ActorId = actorId;
        Version = version;
        OccurredAtUtc = occurredAtUtc;
    }

    public Guid AggregateId { get; }
    public string AggregateType { get; }
    public WorkActorId ActorId { get; }
    public int Version { get; }
}
