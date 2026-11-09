using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface ICommandMiddleware<TCommand, TOut>
    where TCommand : ICommand<TOut>
{
    int Order { get; }

    Task<Result<TOut>> HandleAsync(
        TCommand command,
        Func<TCommand, CancellationToken, Task<Result<TOut>>> next,
        CancellationToken cancellationToken = default
    );
}
