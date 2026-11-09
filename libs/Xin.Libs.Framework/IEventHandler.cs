using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IEventHandler
{
    Task<Result<Unit>> HandleAsync(Event @event, CancellationToken cancellationToken = default);
}

public interface IEventHandler<in TEvent> : IEventHandler
    where TEvent : Event
{
    Task<Result<Unit>> HandleAsync(TEvent @event, CancellationToken cancellationToken = default);

    async Task<Result<Unit>> IEventHandler.HandleAsync(Event @event, CancellationToken ct)
    {
        if (@event is not TEvent typedEvent)
        {
            return Result<Unit>.Failure(
                new Error(
                    $"Invalid event type '{@event.GetType().Name}' for handler '{GetType().Name}'."
                )
            );
        }

        return await HandleAsync(typedEvent, ct);
    }
}

public static class EventHandlerExtensions { }
