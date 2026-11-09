using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IQueryHandler<TQuery, TOut>
    where TQuery : IQuery<TOut>
{
    Task<Result<TOut>> HandleAsync(TQuery query, CancellationToken cancellationToken = default);
}
