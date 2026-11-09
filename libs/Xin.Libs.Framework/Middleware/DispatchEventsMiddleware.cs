using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Xin.Libs.Framework.Middleware;

public sealed class DispatchEventsMiddleware<TCommand, TResult>
    : ICommandMiddleware<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private const int MaxDispatchIterations = 25;
    private readonly IServiceProvider _serviceProvider;
    private readonly IEventSink _eventSink;
    private readonly IUnitOfWorkExecutionContext _executionContext;

    public DispatchEventsMiddleware(
        IServiceProvider serviceProvider,
        IEventSink eventSink,
        IUnitOfWorkExecutionContext executionContext
    )
    {
        _serviceProvider = serviceProvider;
        _eventSink = eventSink;
        _executionContext = executionContext;
    }

    public int Order => 100;

    public async Task<Result<TResult>> HandleAsync(
        TCommand command,
        Func<TCommand, CancellationToken, Task<Result<TResult>>> next,
        CancellationToken cancellationToken = default
    )
    {
        var result = await next(command, cancellationToken);

        if (result.IsFailure)
            return result;

        if (_executionContext.Depth > 1)
            return result;

        var processResult = await ProcessEventsAsync(cancellationToken);
        if (processResult.IsFailure)
            return processResult.Error.ToFailureResult<TResult>();

        return result;
    }

    private async Task<Result<Unit>> ProcessEventsAsync(CancellationToken cancellationToken)
    {
        int iteration = 0;

        while (iteration < MaxDispatchIterations)
        {
            var events = _eventSink.Drain();

            if (events.IsEmpty)
                return Result<Unit>.Success(Unit.Value);

            foreach (var @event in events)
            {
                var handlers = ResolveHandlers(@event);

                foreach (var handler in handlers)
                {
                    var handlerResult = await handler.HandleAsync(@event, cancellationToken);
                    if (handlerResult.IsFailure)
                        return handlerResult.Error.ToFailureResult<Unit>();
                }
            }

            iteration++;
        }

        throw new InvalidOperationException(
            "Max dispatch iterations reached. Possible infinite loop in event handling."
        );
    }

    private IEnumerable<IEventHandler> ResolveHandlers(Event @event)
    {
        var seen = new HashSet<Type>();

        for (
            var currentType = @event.GetType();
            currentType is not null && typeof(Event).IsAssignableFrom(currentType);
            currentType = currentType.BaseType
        )
        {
            var handlers = _serviceProvider.GetKeyedServices<IEventHandler>(currentType);

            foreach (var handler in handlers)
            {
                if (seen.Add(handler.GetType()))
                    yield return handler;
            }
        }
    }
}
