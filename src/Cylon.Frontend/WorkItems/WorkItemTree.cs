using Cylon.Application.Contracts.WorkItems;

namespace Cylon.Frontend.WorkItems;

public sealed class WorkItemTree
{
    private WorkItemTree(
        Dictionary<Guid, WorkItemReadModel> itemsById,
        Dictionary<Guid, IReadOnlyList<WorkItemReadModel>> childrenByParentId,
        WorkItemReadModel[] roots)
    {
        ItemsById = itemsById;
        ChildrenByParentId = childrenByParentId;
        Roots = roots;
    }

    public IReadOnlyDictionary<Guid, WorkItemReadModel> ItemsById { get; }

    public IReadOnlyDictionary<Guid, IReadOnlyList<WorkItemReadModel>> ChildrenByParentId { get; }

    public IReadOnlyList<WorkItemReadModel> Roots { get; }

    public static WorkItemTree Build(IEnumerable<WorkItemReadModel> items)
    {
        var itemList = items.ToArray();
        var itemsById = itemList.ToDictionary(item => item.Id);
        var childrenByParentId = itemList
            .Where(item => item.ParentId is not null)
            .GroupBy(item => item.ParentId!.Value)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<WorkItemReadModel>)group.ToArray());
        var roots = itemList
            .Where(item => item.ParentId is null || !itemsById.ContainsKey(item.ParentId.Value))
            .ToArray();

        return new WorkItemTree(
            itemsById,
            childrenByParentId,
            roots);
    }

    public IReadOnlyList<WorkItemTreeEntry> Traverse() => Traverse(Roots);

    public IReadOnlyList<WorkItemTreeEntry> TraverseFrom(Guid itemId) =>
        ItemsById.TryGetValue(itemId, out var item) ? Traverse([item]) : [];

    private IReadOnlyList<WorkItemTreeEntry> Traverse(IEnumerable<WorkItemReadModel> startingItems)
    {
        var pending = startingItems
            .Reverse()
            .Select(item => (Item: item, Depth: 0))
            .ToList();
        var visited = new HashSet<Guid>();
        var result = new List<WorkItemTreeEntry>();

        while (pending.Count > 0)
        {
            var (item, depth) = pending[^1];
            pending.RemoveAt(pending.Count - 1);
            if (!visited.Add(item.Id))
                continue;

            result.Add(new WorkItemTreeEntry(item, depth));
            if (!ChildrenByParentId.TryGetValue(item.Id, out var children))
                continue;

            for (var index = children.Count - 1; index >= 0; index--)
                pending.Add((children[index], depth + 1));
        }

        return result;
    }
}

public sealed record WorkItemTreeEntry(WorkItemReadModel Item, int Depth);
