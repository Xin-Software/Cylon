using Cylon.Application.Contracts.WorkItemRetrospectives;

namespace Cylon.Application.WorkItemRetrospectives;

public interface IWorkItemRetrospectiveStore
{
    Task<WorkItemRetrospective?> ReadAsync(Guid workItemId, CancellationToken cancellationToken);
    Task AddAsync(WorkItemRetrospective retrospective, CancellationToken cancellationToken);
    Task SaveAsync(WorkItemRetrospective retrospective, CancellationToken cancellationToken);
}
