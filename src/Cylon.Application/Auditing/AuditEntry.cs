using Cylon.Domain.WorkActors;

namespace Cylon.Application.Auditing;

public sealed record AuditEntry(
    Guid EntryId,
    string AggregateType,
    Guid AggregateId,
    int AggregateVersion,
    WorkActorId ActorId,
    DateTimeOffset OccurredAtUtc,
    string EventType,
    int SchemaVersion,
    string SerializedPayload
);
