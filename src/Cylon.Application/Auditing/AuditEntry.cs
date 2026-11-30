using Cylon.Domain.WorkActors;
using Cylon.Domain;

namespace Cylon.Application.Auditing;

public sealed record AuditEntry(
    Guid EntryId,
    string AggregateType,
    Guid AggregateId,
    int AggregateVersion,
    WorkActorId? ActorId,
    DateTimeOffset OccurredAtUtc,
    string EventType,
    int SchemaVersion,
    string SerializedPayload
)
{
    public CallerAttribution Attribution { get; init; } = CallerAttribution.UnknownLegacy();
}
