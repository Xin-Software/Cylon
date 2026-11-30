using Cylon.Application;
using Cylon.Application.WorkItems;
using Cylon.Domain.WorkItems;
using WorkItemReadModel = Cylon.Application.Contracts.WorkItems.WorkItemReadModel;
using Microsoft.EntityFrameworkCore;
using Xin.Libs.Results;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemReader(SqlitePersistenceContext context) : IWorkItemReadStore
{
    public Task<Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>> ReadPageAsync(
        int offset,
        int pageSize,
        WorkItemStatus? status,
        WorkItemKind? kind,
        WorkItemId? parentId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = context.WorkItems.AsNoTracking();
        if (status.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractInteger(item.Payload, "$.Status") == (int)status.Value);
        if (kind.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractInteger(item.Payload, "$.Kind") == (int)kind.Value);
        if (parentId.HasValue)
            query = query.Where(item =>
                SqliteDatabaseFunctions.JsonExtractText(item.Payload, "$.ParentId.Value") == parentId.Value.Value.ToString());

        var totalCount = query.Count();
        var payloads = query
            .OrderByDescending(item =>
                SqliteDatabaseFunctions.JulianDay(
                    SqliteDatabaseFunctions.JsonExtractText(item.Payload, "$.CreatedAt")!))
            .ThenByDescending(item => EF.Functions.Collate(item.Id, "BINARY"))
            .Skip(offset)
            .Take(pageSize)
            .Select(item => item.Payload)
            .ToArray();
        var items = payloads.Select(payload => SqliteWorkItemStore.Deserialize(payload).ToContract()).ToArray();

        return Task.FromResult(Result<(int TotalCount, IReadOnlyList<WorkItemReadModel> Items)>.Success(
            (totalCount, items)
        ));
    }

}
