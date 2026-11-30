using Xin.Libs.Results;

namespace Xin.Libs.Framework.Middleware;

public sealed class UnitOfWorkMiddleware<TCommand, TOut> : ICommandMiddleware<TCommand, TOut>
    where TCommand : ICommand<TOut>
{
    private readonly IUnitOfWork _unitOfWork;

    public UnitOfWorkMiddleware(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public int Order => 0;

    public Task<Result<TOut>> HandleAsync(
        TCommand command,
        Func<TCommand, CancellationToken, Task<Result<TOut>>> next,
        CancellationToken ct = default
    ) =>
        command is IOutsideUnitOfWorkCommand
            ? next(command, ct)
            : _unitOfWork.ExecuteAsync(innerCt => next(command, innerCt), ct);
}
