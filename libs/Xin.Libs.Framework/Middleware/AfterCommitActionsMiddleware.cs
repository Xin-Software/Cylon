using Microsoft.Extensions.Logging;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Xin.Libs.Framework.Middleware;

public sealed class AfterCommitActionsMiddleware<TCommand, TOut>
    : ICommandMiddleware<TCommand, TOut>
    where TCommand : ICommand<TOut>
{
    private readonly IAfterCommitActions _actions;
    private readonly ILogger<AfterCommitActionsMiddleware<TCommand, TOut>> _logger;
    private readonly IUnitOfWorkExecutionContext _executionContext;

    public AfterCommitActionsMiddleware(
        IAfterCommitActions actions,
        ILogger<AfterCommitActionsMiddleware<TCommand, TOut>> logger,
        IUnitOfWorkExecutionContext executionContext
    ) => (_actions, _logger, _executionContext) = (actions, logger, executionContext);

    public int Order => -1;

    public async Task<Result<TOut>> HandleAsync(
        TCommand command,
        Func<TCommand, CancellationToken, Task<Result<TOut>>> next,
        CancellationToken ct = default
    )
    {
        if (_executionContext.Depth > 0)
            return await next(command, ct).ConfigureAwait(false);

        _actions.Clear();
        try
        {
            var result = await next(command, ct).ConfigureAwait(false);
            if (result.IsFailure)
            {
                _actions.Clear();
                return result;
            }

            foreach (var action in _actions.Drain())
            {
                try
                {
                    var actionResult = await action(CancellationToken.None).ConfigureAwait(false);
                    if (actionResult.IsFailure)
                        _logger.LogWarning(
                            "A post-commit action failed: {Error}",
                            actionResult.Error.OrUnknown()
                        );
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "A post-commit action threw an exception.");
                }
            }

            return result;
        }
        finally
        {
            _actions.Clear();
        }
    }
}
