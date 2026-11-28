using Cylon.Api.Projects;
using Cylon.Domain;
using Cylon.Domain.WorkItems;
using Cylon.Domain.Plans;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal sealed class WorkItemChangesEventHandler(
    IAfterCommitActions afterCommitActions,
    WorkItemChangesBroadcaster broadcaster,
    ProjectSelection project) : IEventHandler<WorkDomainEvent>
{
    public Task<Result<Unit>> HandleAsync(
        WorkDomainEvent workEvent,
        CancellationToken cancellationToken = default)
    {
        if (workEvent.AggregateType is nameof(WorkItem) or nameof(Plan))
        {
            var notification = new WorkItemChangeNotification(workEvent.AggregateId, workEvent.Version,
                workEvent.AggregateType == nameof(Plan) ? "plan-change" : "work-item-change");
            afterCommitActions.Enqueue(_ =>
            {
                broadcaster.Publish(notification, project.ProjectId);
                return Task.FromResult(Result<Unit>.Success(Unit.Value));
            });
        }

        return Task.FromResult(Result<Unit>.Success(Unit.Value));
    }
}
