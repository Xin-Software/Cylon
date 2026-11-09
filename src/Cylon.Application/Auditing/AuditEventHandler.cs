using System.Text.Json;
using Cylon.Domain;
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
        if (@event is not WorkDomainEvent workEvent)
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
            workEvent.AggregateType,
            workEvent.AggregateId,
            workEvent.Version,
            workEvent.ActorId,
            workEvent.OccurredAtUtc,
            eventType.FullName ?? eventType.Name,
            1,
            JsonSerializer.Serialize(@event, eventType)
        );

        return auditLog.AppendAsync(entry, cancellationToken);
    }
}
