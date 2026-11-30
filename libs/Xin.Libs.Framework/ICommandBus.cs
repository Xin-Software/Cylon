using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface ICommandBus
{
    Task<Result<TOut>> SendAsync<TCommand, TOut>(
        TCommand command,
        CancellationToken cancellationToken = default
    )
        where TCommand : ICommand<TOut>;
}

public sealed class CommandBus : ICommandBus
{
    private readonly IServiceProvider _serviceProvider;

    public CommandBus(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public Task<Result<TOut>> SendAsync<TCommand, TOut>(
        TCommand command,
        CancellationToken cancellationToken = default
    )
        where TCommand : ICommand<TOut>
    {
        var handler = _serviceProvider.GetRequiredService<ICommandHandler<TCommand, TOut>>();
        var middlewares = _serviceProvider
            .GetServices<ICommandMiddleware<TCommand, TOut>>()
            .OrderBy(m => m.Order)
            .ToArray();

        Func<TCommand, CancellationToken, Task<Result<TOut>>> pipeline = (
            cmd,
            innerCancellationToken
        ) => handler.HandleAsync(cmd, innerCancellationToken);

        foreach (var middleware in middlewares.Reverse())
        {
            var next = pipeline;
            pipeline = (cmd, innerCancellationToken) =>
                middleware.HandleAsync(cmd, next, innerCancellationToken);
        }

        return ExecuteAndUnwrapAsync(command, pipeline, cancellationToken);
    }

    private static async Task<Result<TOut>> ExecuteAndUnwrapAsync<TCommand, TOut>(
        TCommand command,
        Func<TCommand, CancellationToken, Task<Result<TOut>>> pipeline,
        CancellationToken cancellationToken = default
    )
        where TCommand : ICommand<TOut>
    {
        var update = await pipeline(command, cancellationToken).ConfigureAwait(false);

        return update.IsFailure
            ? Result<TOut>.Failure(update.Error.OrUnknown())
            : Result<TOut>.Success(update.Value!);
    }
}
