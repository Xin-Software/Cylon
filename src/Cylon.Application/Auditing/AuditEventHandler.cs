using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
using Cylon.Domain.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Application.Auditing;

public sealed class AuditEventHandler(IAuditLog auditLog) : IEventHandler<Event>
{
    public Task<Result<Unit>> HandleAsync(
        Event @event,
        CancellationToken cancellationToken = default
    )
    {
        var (aggregateType, aggregateId, aggregateVersion, actorId, occurredAt, attribution) = @event switch
        {
            WorkDomainEvent workEvent =>
                (workEvent.AggregateType, workEvent.AggregateId, workEvent.Version, workEvent.ActorId,
                    workEvent.OccurredAtUtc, workEvent.Attribution),
            KnowledgeDomainEvent knowledgeEvent when knowledgeEvent.Attribution is not null =>
                ("KnowledgeDocument", knowledgeEvent.DocumentId.Value, knowledgeEvent.Revision, (WorkActorId?)null,
                    knowledgeEvent.OccurredAtUtc, knowledgeEvent.Attribution),
            KnowledgeDomainEvent knowledgeEvent when Guid.TryParse(knowledgeEvent.Actor, out var knowledgeActor) =>
                ("KnowledgeDocument", knowledgeEvent.DocumentId.Value, knowledgeEvent.Revision,
                    (WorkActorId?)new WorkActorId(knowledgeActor), knowledgeEvent.OccurredAtUtc, null),
            _ => (null, Guid.Empty, 0, null, default, (CallerAttribution?)null)
        };
        if (aggregateType is null)
        {
            return Task.FromResult(
                Result<Unit>.Failure(
                    new Error($"Event type '{@event.GetType().Name}' cannot be audited.")
                )
            );
        }

        var eventType = @event.GetType();
        var entry = new AuditEntry(
            GuidFactory.New(),
            aggregateType,
            aggregateId,
            aggregateVersion,
            actorId,
            occurredAt,
            eventType.FullName ?? eventType.Name,
            attribution is null ? 1 : 2,
            JsonSerializer.Serialize(@event, eventType)
        )
        {
            Attribution = attribution ?? CallerAttribution.UnknownLegacy()
        };

        return auditLog.AppendAsync(entry, cancellationToken);
    }
}
