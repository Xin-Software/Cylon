using Cylon.Application.Contracts.WorkItems;

namespace Cylon.Frontend.WorkItems;

public sealed class WorkItemHierarchy(WorkItemViewState state)
{
    private readonly WorkItemViewState _state = state;
    private readonly HashSet<Guid> _searchCollapsedIds = [];

    public static string SectionId(Guid? planId) => $"work-item-tree-{planId?.ToString("N") ?? "unplanned"}";

    public void SearchChanged() => _searchCollapsedIds.Clear();

    public void ToggleItem(Guid itemId, bool isExpanded)
    {
        if (isExpanded)
            _searchCollapsedIds.Add(itemId);
        else
            _searchCollapsedIds.Remove(itemId);
        _state.SetExpanded(itemId, !isExpanded);
    }

    public void OpenSelectedPath(WorkItemReadModel item, IEnumerable<WorkItemReadModel> items)
    {
        _state.SetSectionExpanded(SectionId(item.PlanId), true);
        var itemsById = items.ToDictionary(candidate => candidate.Id);
        var visited = new HashSet<Guid> { item.Id };
        var parentId = item.ParentId;
        while (parentId is { } id && visited.Add(id) && itemsById.TryGetValue(id, out var parent))
        {
            _state.SetExpanded(parent.Id, true);
            parentId = parent.ParentId;
        }
    }

    public sealed class BulkScope(IReadOnlyList<WorkItemTreeFilterEntry> entries)
    {
        internal IReadOnlyList<WorkItemTreeFilterEntry> Entries { get; } = entries;
        public int Count => Entries.Count;
    }

    public BulkScope FilteredScope(WorkItemTree tree) => new(tree.ProjectFilter(_state.Matches));

    public void ExpandScope(BulkScope scope) => SetScopeExpanded(scope.Entries, true);

    public Guid? CollapseScope(BulkScope scope)
    {
        var entries = scope.Entries;
        SetScopeExpanded(entries, false);
        var itemIds = entries.Select(entry => entry.Item.Id).ToHashSet();
        return entries.Where(entry => entry.Item.ParentId is not { } parentId || !itemIds.Contains(parentId))
            .Select(entry => (Guid?)entry.Item.Id).FirstOrDefault();
    }

    private void SetScopeExpanded(IReadOnlyList<WorkItemTreeFilterEntry> entries, bool expanded)
    {
        var parentIds = entries.Where(entry => entry.Item.ParentId is not null)
            .Select(entry => entry.Item.ParentId!.Value).ToHashSet();
        var expandableIds = entries.Where(entry => parentIds.Contains(entry.Item.Id))
            .Select(entry => entry.Item.Id).ToArray();
        foreach (var planId in entries.Select(entry => entry.Item.PlanId).Distinct())
            _state.SetSectionExpanded(SectionId(planId), expanded);
        if (expanded) _searchCollapsedIds.ExceptWith(expandableIds);
        else _searchCollapsedIds.UnionWith(expandableIds);
        _state.SetScopeExpanded(expandableIds, expanded);
    }

    public (WorkItemExplorerRow Row, Guid? Target, bool ExpansionChanged)? HandleKeyboard(IReadOnlyList<WorkItemExplorerGroup> groups, Guid itemId, string key)
    {
        var rows = groups.SelectMany(group => group.Rows).ToArray();
        var index = Array.FindIndex(rows, row => row.Entry.Item.Id == itemId);
        if (index < 0) return null;
        var row = rows[index];
        Guid? target = key switch
        {
            "ArrowDown" when index < rows.Length - 1 => rows[index + 1].Entry.Item.Id,
            "ArrowUp" when index > 0 => rows[index - 1].Entry.Item.Id,
            "Home" => rows[0].Entry.Item.Id,
            "End" => rows[^1].Entry.Item.Id,
            "ArrowRight" when row.HasChildren && row.IsExpanded =>
                rows.FirstOrDefault(candidate => candidate.Entry.Item.ParentId == itemId)?.Entry.Item.Id,
            "ArrowLeft" when !(row.HasChildren && row.IsExpanded) && row.Entry.Item.ParentId is { } parentId &&
                             rows.Any(candidate => candidate.Entry.Item.Id == parentId) => parentId,
            _ => null
        };
        var expansionChanged = target is null &&
            ((key == "ArrowRight" && row.HasChildren && !row.IsExpanded) ||
             (key == "ArrowLeft" && row.HasChildren && row.IsExpanded));
        if (expansionChanged)
            ToggleItem(itemId, row.IsExpanded);
        return (row, target, expansionChanged);
    }

    public Guid? ToggleGroup(IReadOnlyList<WorkItemExplorerGroup> groups, Guid? planId)
    {
        var group = groups.FirstOrDefault(candidate => candidate.PlanId == planId);
        var focus = group is { IsExpanded: true, Rows.Count: > 0 }
            ? group.Rows[0].Entry.Item.Id
            : (Guid?)null;
        _state.SetSectionExpanded(SectionId(planId), !_state.IsSectionExpanded(SectionId(planId), true));
        return focus;
    }

    public IReadOnlyList<WorkItemExplorerGroup> Groups(WorkItemTree tree, IReadOnlyDictionary<Guid, string> planTitles)
    {
        var projected = tree.ProjectFilter(_state.Matches);
        return projected.GroupBy(entry => entry.Item.PlanId)
            .OrderBy(group => group.Key is null)
            .ThenBy(group => group.Key is { } planId ? planTitles.GetValueOrDefault(planId, "") : "No plan",
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key)
            .Select(group =>
            {
                var entries = group.ToArray();
                var groupIds = entries.Select(entry => entry.Item.Id).ToHashSet();
                var roots = entries
                    .Where(entry => entry.Item.ParentId is not { } parentId || !groupIds.Contains(parentId))
                    .ToArray();
                var childrenByParentId = entries
                    .Where(entry => entry.Item.ParentId is { } parentId && groupIds.Contains(parentId))
                    .GroupBy(entry => entry.Item.ParentId!.Value)
                    .ToDictionary(children => children.Key, children => children.ToArray());
                var searchExpandedIds = SearchExpandedIds(entries, tree.ItemsById);
                var isExpanded = _state.IsSectionExpanded(SectionId(group.Key), true);
                var visibleExpandedParents = new HashSet<Guid>();
                var rows = new List<WorkItemExplorerRow>();

                if (isExpanded)
                {
                    foreach (var entry in entries)
                    {
                        var parentId = entry.Item.ParentId is { } id && groupIds.Contains(id)
                            ? id
                            : (Guid?)null;
                        if (parentId is { } visibleParentId &&
                            !visibleExpandedParents.Contains(visibleParentId))
                            continue;

                        var siblings = parentId is { } siblingParentId
                            ? childrenByParentId[siblingParentId]
                            : roots;
                        var hasChildren = childrenByParentId.ContainsKey(entry.Item.Id);
                        var isRowExpanded = _state.IsExpanded(entry.Item.Id) ||
                                            (searchExpandedIds.Contains(entry.Item.Id) &&
                                             !_searchCollapsedIds.Contains(entry.Item.Id));
                        rows.Add(new WorkItemExplorerRow(
                            entry,
                            siblings.Length,
                            Array.FindIndex(siblings, sibling => sibling.Item.Id == entry.Item.Id) + 1,
                            tree.CountDescendants(entry.Item.Id),
                            hasChildren,
                            isRowExpanded));

                        if (hasChildren && isRowExpanded)
                            visibleExpandedParents.Add(entry.Item.Id);
                    }
                }

                return new WorkItemExplorerGroup(
                    group.Key,
                    group.Key is { } planId ? planTitles.GetValueOrDefault(planId, "Unknown plan") : "No plan",
                    entries.Count(entry => entry.IsDirectMatch),
                    isExpanded,
                    rows);
            })
            .ToArray();
    }

    private HashSet<Guid> SearchExpandedIds(
        IReadOnlyList<WorkItemTreeFilterEntry> entries,
        IReadOnlyDictionary<Guid, WorkItemReadModel> itemsById)
    {
        var expandedIds = new HashSet<Guid>();
        if (string.IsNullOrWhiteSpace(_state.Context.SearchText))
            return expandedIds;

        foreach (var entry in entries.Where(entry => entry.IsDirectMatch))
        {
            var visited = new HashSet<Guid> { entry.Item.Id };
            var item = entry.Item;
            while (item.ParentId is { } parentId &&
                   itemsById.TryGetValue(parentId, out var parent) &&
                   visited.Add(parentId))
            {
                expandedIds.Add(parentId);
                item = parent;
            }
        }

        return expandedIds;
    }

}
