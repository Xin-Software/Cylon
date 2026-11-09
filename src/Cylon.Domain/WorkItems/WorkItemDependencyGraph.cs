using Cylon.Domain.Plans;

namespace Cylon.Domain.WorkItems;

public sealed class WorkItemDependencyGraph
{
    private readonly Dictionary<WorkItemId, WorkItemId[]> _dependencies;
    private readonly Dictionary<WorkItemId, PlanId?> _planIds;

    public WorkItemDependencyGraph(IEnumerable<WorkItem> workItems)
    {
        var items = workItems.ToArray();
        _dependencies = items.ToDictionary(item => item.Id, item => item.Dependencies);
        _planIds = items.ToDictionary(item => item.Id, item => item.PlanId);
    }

    public Result<Unit> Validate(WorkItemId targetId, WorkItemId[] proposedDependencies)
    {
        var targetPlanId = _planIds.GetValueOrDefault(targetId);
        return Validate(targetId, proposedDependencies, targetPlanId);
    }

    public Result<Unit> Validate(
        WorkItemId targetId, WorkItemId[] proposedDependencies, PlanId? targetPlanId)
    {
        if (_planIds.TryGetValue(targetId, out var snapshotPlanId) && snapshotPlanId != targetPlanId)
            return Error.Validation("The target work item's plan identity differs from the dependency graph.")
                .ToFailureResult<Unit>();

        var complete = new HashSet<WorkItemId>();
        var active = new HashSet<WorkItemId>();
        var path = new List<WorkItemId>();
        var pending = new Stack<(WorkItemId Id, bool Exit)>();
        pending.Push((targetId, false));

        while (pending.TryPop(out var visit))
        {
            if (visit.Exit)
            {
                active.Remove(visit.Id);
                path.RemoveAt(path.Count - 1);
                complete.Add(visit.Id);
                continue;
            }

            if (complete.Contains(visit.Id))
                continue;

            if (!active.Add(visit.Id))
            {
                var cycle = path.Skip(path.IndexOf(visit.Id)).Append(visit.Id);
                return Error.Validation(
                    $"Dependency cycle: {string.Join(" -> ", cycle.Select(id => id.Value))}.")
                    .ToFailureResult<Unit>();
            }

            WorkItemId[] dependencies;
            if (visit.Id == targetId)
                dependencies = proposedDependencies;
            else if (!_dependencies.TryGetValue(visit.Id, out dependencies!))
                return Error.Validation($"Dependency target {visit.Id.Value} is missing from the graph.")
                    .ToFailureResult<Unit>();

            var sourcePlanId = visit.Id == targetId ? targetPlanId : _planIds[visit.Id];
            foreach (var dependency in dependencies)
                if (_planIds.TryGetValue(dependency, out var dependencyPlanId)
                    && sourcePlanId != dependencyPlanId)
                    return Error.Validation("Dependency items must belong to the same plan.")
                        .ToFailureResult<Unit>();

            path.Add(visit.Id);
            pending.Push((visit.Id, true));
            for (var i = dependencies.Length - 1; i >= 0; i--)
                pending.Push((dependencies[i], false));
        }

        return Result<Unit>.Success();
    }
}
