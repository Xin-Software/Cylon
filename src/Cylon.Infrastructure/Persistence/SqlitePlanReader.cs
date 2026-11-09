using Cylon.Application.Plans;
using Cylon.Application.Contracts.Plans;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqlitePlanReader(SqlitePersistenceContext context) : IPlanReadStore
{
    public Task<Result<(int TotalCount, IReadOnlyList<PlanReadModel> Items)>> ReadPageAsync(
        int offset,
        int pageSize,
        PlanStatus? status,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = context.Plans.AsNoTracking();
        if (status.HasValue)
            query = query.Where(model =>
                SqliteDatabaseFunctions.JsonExtractInteger(model.Payload, "$.Status") == (int)status.Value);
        var totalCount = query.Count();
        var payloads = query
            .OrderByDescending(model =>
                SqliteDatabaseFunctions.JulianDay(
                    SqliteDatabaseFunctions.JsonExtractText(model.Payload, "$.CreatedAt")!))
            .ThenByDescending(model => EF.Functions.Collate(model.Id, "BINARY"))
            .Skip(offset)
            .Take(pageSize)
            .Select(model => model.Payload)
            .ToArray();
        var items = payloads.Select(payload => SqlitePlanStore.Deserialize(payload).ToContract()).ToArray();
        return Task.FromResult(Result<(int TotalCount, IReadOnlyList<PlanReadModel> Items)>.Success(
            (totalCount, items)));
    }
}
