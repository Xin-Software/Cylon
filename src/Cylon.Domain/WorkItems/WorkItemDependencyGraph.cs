namespace Cylon.Domain.WorkItems;

public sealed class WorkItemDependencyGraph
{
    private readonly Dictionary<WorkItemId, WorkItemId[]> _dependencies;

    public WorkItemDependencyGraph(IEnumerable<WorkItem> workItems)
    {
        _dependencies = workItems.ToDictionary(item => item.Id, item => item.Dependencies);
    }

    public Result<Unit> Validate(WorkItemId targetId, WorkItemId[] proposedDependencies)
    {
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

            path.Add(visit.Id);
            pending.Push((visit.Id, true));
            for (var i = dependencies.Length - 1; i >= 0; i--)
                pending.Push((dependencies[i], false));
        }

        return Result<Unit>.Success();
    }
}
