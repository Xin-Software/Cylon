using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IStore<T, TId> where T : IAggregateRoot
{
    Result<Unit> Add(T item);
    Task<Result<T>> LoadAsync(TId id, CancellationToken cancellationToken = default);
    Task<Result<Unit>> SaveAsync(T item, CancellationToken cancellationToken = default);
}
