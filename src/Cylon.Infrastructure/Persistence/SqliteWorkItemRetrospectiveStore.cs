using System.Text.Json;
using Cylon.Application.Contracts.WorkItemRetrospectives;
using Cylon.Application.WorkItemRetrospectives;
using Cylon.Infrastructure.Persistence.Models;
using Microsoft.EntityFrameworkCore;

namespace Cylon.Infrastructure.Persistence;

internal sealed class SqliteWorkItemRetrospectiveStore(SqlitePersistenceContext context)
    : IWorkItemRetrospectiveStore
{
    public async Task<WorkItemRetrospective?> ReadAsync(Guid workItemId, CancellationToken cancellationToken)
    {
        var payload = await context.WorkItemRetrospectives.AsNoTracking()
            .Where(record => record.WorkItemId == workItemId.ToString())
            .Select(record => record.Payload).SingleOrDefaultAsync(cancellationToken);
        return payload is null ? null : JsonSerializer.Deserialize<WorkItemRetrospective>(payload)
            ?? throw new InvalidOperationException("The stored work item retrospective is invalid.");
    }

    public async Task AddAsync(WorkItemRetrospective retrospective, CancellationToken cancellationToken)
    {
        context.WorkItemRetrospectives.Add(new WorkItemRetrospectiveModel
        {
            WorkItemId = retrospective.WorkItemId.ToString(),
            Payload = JsonSerializer.Serialize(retrospective)
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveAsync(WorkItemRetrospective retrospective, CancellationToken cancellationToken)
    {
        var row = await context.WorkItemRetrospectives.SingleAsync(
            record => record.WorkItemId == retrospective.WorkItemId.ToString(), cancellationToken);
        row.Payload = JsonSerializer.Serialize(retrospective);
        await context.SaveChangesAsync(cancellationToken);
    }
}
