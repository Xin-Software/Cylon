using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface ICommandHandler<TCommand, TOut>
    where TCommand : ICommand<TOut>
{
    Task<Result<TOut>> HandleAsync(TCommand command, CancellationToken cancellationToken = default);
}
