using System.Text.Json;
using Cylon.Domain;
using Cylon.Domain.Knowledge;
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
        var (aggregateType, aggregateId, aggregateVersion, actorId, occurredAt) = @event switch
        {
            WorkDomainEvent workEvent =>
                (workEvent.AggregateType, workEvent.AggregateId, workEvent.Version, workEvent.ActorId.Value,
                    workEvent.OccurredAtUtc),
            KnowledgeDomainEvent knowledgeEvent when Guid.TryParse(knowledgeEvent.Actor, out var knowledgeActor) =>
                ("KnowledgeDocument", knowledgeEvent.DocumentId.Value, knowledgeEvent.Revision, knowledgeActor,
                    knowledgeEvent.OccurredAtUtc),
            _ => (null, Guid.Empty, 0, Guid.Empty, default)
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
            new Cylon.Domain.WorkActors.WorkActorId(actorId),
            occurredAt,
            eventType.FullName ?? eventType.Name,
            1,
            JsonSerializer.Serialize(@event, eventType)
        );

        return auditLog.AppendAsync(entry, cancellationToken);
    }
}
