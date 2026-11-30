using Cylon.Domain.WorkActors;
using System.Text.Json.Serialization;

namespace Cylon.Domain;

public abstract record WorkDomainEvent : Event
{
    protected WorkDomainEvent(
        Guid aggregateId,
        string aggregateType,
        MutationContext context,
        int version)
    {
        AggregateId = aggregateId;
        AggregateType = aggregateType;
        ActorId = context.LegacyActorId;
        Attribution = context.Attribution;
        Version = version;
        OccurredAtUtc = context.Now;
    }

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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkActorId? ActorId { get; }
    public int Version { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CallerAttribution? Attribution { get; }
}
