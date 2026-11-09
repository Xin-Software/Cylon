using Microsoft.Extensions.DependencyInjection;
using Xin.Libs.Results;

namespace Xin.Libs.Framework;

public interface IQueryBus
{
    Task<Result<TOut>> GetAsync<TQuery, TOut>(
        TQuery query,
        CancellationToken cancellationToken = default
    )
        where TQuery : IQuery<TOut>;
}

public sealed class QueryBus : IQueryBus
{
    private readonly IServiceProvider _serviceProvider;

    public QueryBus(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public Task<Result<TOut>> GetAsync<TQuery, TOut>(
        TQuery query,
        CancellationToken cancellationToken = default
    )
        where TQuery : IQuery<TOut>
    {
        var handler = _serviceProvider.GetRequiredService<IQueryHandler<TQuery, TOut>>();
        return handler.HandleAsync(query, cancellationToken);
    }
}
