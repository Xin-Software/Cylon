using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteUnitOfWork(
    SqliteTransaction transaction,
    IEventSink eventSink,
    IUnitOfWorkExecutionContext executionContext
) : IUnitOfWork
{
    public async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default
    )
    {
        if (transaction.IsActive && executionContext.Depth > 0)
            return await ExecuteNestedAsync(operation, cancellationToken);

        await transaction.Gate.WaitAsync(cancellationToken);
        try
        {
            transaction.Begin();
            using var scope = executionContext.Enter();
            var result = await operation(cancellationToken);
            if (result.IsFailure)
            {
                eventSink.Clear();
                return result;
            }

            if (transaction.Failure is { } nestedFailure)
            {
                eventSink.Clear();
                return Result<T>.Failure(nestedFailure);
            }

            cancellationToken.ThrowIfCancellationRequested();
            transaction.Transaction!.Commit();
            return result;
        }
        catch
        {
            eventSink.Clear();
            throw;
        }
        finally
        {
            transaction.End();
            transaction.Gate.Release();
        }
    }

    private async Task<Result<T>> ExecuteNestedAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken
    )
    {
        using var scope = executionContext.Enter();
        try
        {
            var result = await operation(cancellationToken);
            if (result.IsFailure)
            {
                transaction.MarkFailed(result.Error.OrUnknown());
                eventSink.Clear();
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception exception)
        {
            transaction.MarkFailed(new SystemError(exception.Message));
            eventSink.Clear();
            throw;
        }
    }
}
