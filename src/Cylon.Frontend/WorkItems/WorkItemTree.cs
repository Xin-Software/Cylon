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

    private Dictionary<Guid, int>? _descendantCounts;

    public int CountDescendants(Guid itemId)
    {
        if (_descendantCounts is null)
        {
            var counts = new Dictionary<Guid, int>();
            var entries = Traverse();
            // Pre-order traversal reaches each child through its parent, so reverse order counts children first.
            for (var index = entries.Count - 1; index >= 0; index--)
            {
                var entry = entries[index];
                if (entry.Depth == 0 || entry.Item.ParentId is not { } parentId)
                    continue;
                counts[parentId] = counts.GetValueOrDefault(parentId) + counts.GetValueOrDefault(entry.Item.Id) + 1;
            }
            _descendantCounts = counts;
        }

        return _descendantCounts.GetValueOrDefault(itemId);
    }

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

    public IReadOnlyList<WorkItemTreeFilterEntry> ProjectFilter(
        Func<WorkItemReadModel, bool> matches)
    {
        var entries = Traverse();
        var directMatchIds = entries
            .Where(entry => matches(entry.Item))
            .Select(entry => entry.Item.Id)
            .ToHashSet();
        var includedIds = new HashSet<Guid>(directMatchIds);

        foreach (var directMatchId in directMatchIds)
        {
            var item = ItemsById[directMatchId];
            var visited = new HashSet<Guid> { directMatchId };
            while (item.ParentId is { } parentId &&
                   ItemsById.TryGetValue(parentId, out var parent) &&
                   visited.Add(parentId))
            {
                includedIds.Add(parentId);
                item = parent;
            }
        }

        return entries
            .Where(entry => includedIds.Contains(entry.Item.Id))
            .Select(entry => new WorkItemTreeFilterEntry(
                entry.Item,
                entry.Depth,
                directMatchIds.Contains(entry.Item.Id)))
            .ToArray();
    }

    public WorkItemProgressSummary SummarizeProgress(Guid itemId)
    {
        var descendants = TraverseFrom(itemId)
            .Where(entry => entry.Depth > 0)
            .ToArray();

        return new WorkItemProgressSummary(
            Summarize(descendants.Where(entry => entry.Depth == 1)),
            Summarize(descendants));
    }

    private static WorkItemProgress Summarize(IEnumerable<WorkItemTreeEntry> entries)
    {
        var eligibleItems = entries
            .Where(entry => entry.Item.Status != WorkItemStatus.Cancelled)
            .ToArray();

        return new WorkItemProgress(
            eligibleItems.Length,
            eligibleItems.Count(entry => entry.Item.Status == WorkItemStatus.Done));
    }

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

public sealed record WorkItemTreeFilterEntry(WorkItemReadModel Item, int Depth, bool IsDirectMatch);

public sealed record WorkItemProgressSummary(
    WorkItemProgress DirectChildren,
    WorkItemProgress Descendants);

public sealed record WorkItemProgress(
    int TotalCount,
    int CompletedCount)
{
    public decimal CompletionPercentage =>
        TotalCount == 0 ? 0 : (decimal)CompletedCount * 100 / TotalCount;
}
