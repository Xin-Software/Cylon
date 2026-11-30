using Cylon.Domain.Plans;

namespace Cylon.Domain.WorkItems;

public sealed class WorkItemHierarchySnapshot
{
    private readonly Dictionary<WorkItemId, Entry> _items;
    private readonly Dictionary<WorkItemId, WorkItemId[]> _children;

    private WorkItemHierarchySnapshot(Dictionary<WorkItemId, Entry> items)
    {
        _items = items;
        _children = items.Where(pair => pair.Value.ParentId.HasValue)
            .GroupBy(pair => pair.Value.ParentId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Key).ToArray());
    }

    // The application supplies an authoritative inventory from the same protected store read.
    public static Result<WorkItemHierarchySnapshot> Create(
        IEnumerable<WorkItem> workItems, IEnumerable<WorkItemId> authoritativeItemIds)
    {
        if (workItems is null || authoritativeItemIds is null)
            return Error.Validation("Complete work items and an authoritative item inventory are required.")
                .ToFailureResult<WorkItemHierarchySnapshot>();

        var supplied = workItems.ToArray();
        var inventory = authoritativeItemIds.ToArray();
        if (supplied.Any(item => item is null)
            || inventory.Any(id => id.Value == Guid.Empty)
            || inventory.Distinct().Count() != inventory.Length
            || supplied.Select(item => item.Id).Distinct().Count() != supplied.Length
            || !inventory.ToHashSet().SetEquals(supplied.Select(item => item.Id)))
            return Error.Validation("The hierarchy must contain every authoritative item exactly once.")
                .ToFailureResult<WorkItemHierarchySnapshot>();

        var snapshot = new WorkItemHierarchySnapshot(supplied.ToDictionary(item => item.Id, Capture));
        var validation = snapshot.ValidateGraphs();
        return validation.IsFailure
            ? validation.Error.ToFailureResult<WorkItemHierarchySnapshot>()
            : snapshot.ToResult();
    }

    internal Result<Unit> ValidateCurrent(WorkItem item)
    {
        if (!_items.TryGetValue(item.Id, out var entry))
            return Error.Validation("The target work item is missing from the hierarchy.")
                .ToFailureResult<Unit>();
        var state = item.CurrentState;
        var comparable = state with
        {
            Dependencies = entry.State.Dependencies,
            VerificationCriteria = entry.State.VerificationCriteria
        };
        if (entry.ParentId != item.ParentId || entry.PlanId != item.PlanId || entry.State != comparable
            || !entry.State.Dependencies.SequenceEqual(state.Dependencies)
            || !entry.State.VerificationCriteria.SequenceEqual(state.VerificationCriteria))
            return Error.Validation("The hierarchy does not match the current target work item.")
                .ToFailureResult<Unit>();
        return Result<Unit>.Success();
    }

    public Result<Unit> ValidateCompletion(WorkItem item)
    {
        if (item is null)
            return Error.Validation("A work item is required.").ToFailureResult<Unit>();
        var validation = ValidateCurrent(item);
        if (validation.IsFailure)
            return validation;

        var pending = new Stack<WorkItemId>(_children.GetValueOrDefault(item.Id, []));
        while (pending.TryPop(out var id))
        {
            var child = _items[id];
            if (child.State.Status == WorkItemStatus.Cancelled)
                continue;
            if (child.State.Status != WorkItemStatus.Done)
                return Error.Validation($"Open child {id.Value} prevents parent completion.")
                    .ToFailureResult<Unit>();
            foreach (var descendant in _children.GetValueOrDefault(id, []))
                pending.Push(descendant);
        }
        return Result<Unit>.Success();
    }

    internal Result<Unit> ValidateDependencies(WorkItem item, WorkItemId[] dependencies)
    {
        var current = ValidateCurrent(item);
        if (current.IsFailure)
            return current;
        var proposed = new Dictionary<WorkItemId, Entry>(_items)
        {
            [item.Id] = new(item.ParentId, item.PlanId,
                item.CurrentState with { Dependencies = dependencies.ToArray() })
        };
        return new WorkItemHierarchySnapshot(proposed).ValidateGraphs();
    }

    internal Result<Unit> ValidateDecomposition(
        WorkItem parent, WorkItem[] children, WorkItem.State? proposedParentState = null)
    {
        var current = ValidateCurrent(parent);
        if (current.IsFailure)
            return current;
        var proposed = new Dictionary<WorkItemId, Entry>(_items);
        if (proposedParentState.HasValue)
            proposed[parent.Id] = new(parent.ParentId, parent.PlanId, proposedParentState.Value);
        foreach (var child in children)
        {
            if (!proposed.TryAdd(child.Id, Capture(child)))
                return Error.Validation("Child IDs must be new and unique.")
                    .ToFailureResult<Unit>();
        }

        var childIds = children.Select(child => child.Id).ToHashSet();
        foreach (var child in children)
        {
            var ancestor = child.ParentId;
            var visited = new HashSet<WorkItemId>();
            while (ancestor != parent.Id)
            {
                if (!ancestor.HasValue || !childIds.Contains(ancestor.Value) || !visited.Add(ancestor.Value))
                    return Error.Validation("Every proposed child must belong to the target parent's new subtree.")
                        .ToFailureResult<Unit>();
                ancestor = proposed[ancestor.Value].ParentId;
            }
        }
        return new WorkItemHierarchySnapshot(proposed).ValidateGraphs();
    }

    private Result<Unit> ValidateGraphs()
    {
        foreach (var (id, item) in _items)
        {
            if (item.ParentId.HasValue && !_items.ContainsKey(item.ParentId.Value))
                return Error.Validation($"Parent {item.ParentId.Value.Value} is missing from the hierarchy.")
                    .ToFailureResult<Unit>();
            if (item.ParentId.HasValue && item.PlanId != _items[item.ParentId.Value].PlanId)
                return Error.Validation("A work item and its parent must belong to the same plan.")
                    .ToFailureResult<Unit>();
            foreach (var dependency in item.State.Dependencies)
            {
                if (!_items.ContainsKey(dependency))
                    return Error.Validation($"Dependency target {dependency.Value} is missing from the hierarchy.")
                        .ToFailureResult<Unit>();
                if (item.PlanId != _items[dependency].PlanId)
                    return Error.Validation("Dependency items must belong to the same plan.")
                        .ToFailureResult<Unit>();
            }
        }

        var containment = _items.ToDictionary(pair => pair.Key,
            pair => pair.Value.ParentId.HasValue ? new[] { pair.Value.ParentId.Value } : []);
        var containmentResult = CheckCycles(containment, "Containment");
        if (containmentResult.IsFailure)
            return containmentResult;
        var dependencies = _items.ToDictionary(pair => pair.Key, pair => pair.Value.State.Dependencies.ToArray());
        var dependencyResult = CheckCycles(dependencies, "Dependency");
        if (dependencyResult.IsFailure)
            return dependencyResult;

        var waits = _items.ToDictionary(pair => pair.Key, pair =>
            pair.Value.State.Status == WorkItemStatus.Cancelled
                ? []
                : (pair.Value.State.Status == WorkItemStatus.Done
                        ? []
                        : pair.Value.State.Dependencies.Where(id => _items[id].State.Status != WorkItemStatus.Done))
                    .Concat(_children.GetValueOrDefault(pair.Key, [])
                        .Where(id => _items[id].State.Status != WorkItemStatus.Cancelled))
                    .Distinct().ToArray());
        return CheckCycles(waits, "Completion wait");
    }

    private static Result<Unit> CheckCycles(Dictionary<WorkItemId, WorkItemId[]> edges, string label)
    {
        var complete = new HashSet<WorkItemId>();
        var active = new HashSet<WorkItemId>();
        var path = new List<WorkItemId>();
        foreach (var root in edges.Keys)
        {
            var pending = new Stack<(WorkItemId Id, bool Exit)>();
            pending.Push((root, false));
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
                        $"{label} cycle: {string.Join(" -> ", cycle.Select(id => id.Value))}.")
                        .ToFailureResult<Unit>();
                }
                path.Add(visit.Id);
                pending.Push((visit.Id, true));
                foreach (var next in edges[visit.Id].Reverse())
                    pending.Push((next, false));
            }
        }
        return Result<Unit>.Success();
    }

    private static Entry Capture(WorkItem item) => new(item.ParentId, item.PlanId, item.CurrentState with
    {
        Dependencies = item.Dependencies,
        VerificationCriteria = item.VerificationCriteria
    });

    private readonly record struct Entry(WorkItemId? ParentId, PlanId? PlanId, WorkItem.State State);
}
