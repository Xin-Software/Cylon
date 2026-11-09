using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IUnitOfWork
{
    Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default
    );
}
