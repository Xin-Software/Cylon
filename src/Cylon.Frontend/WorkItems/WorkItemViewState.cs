using Cylon.Application.Contracts.WorkItems;

namespace Cylon.Frontend.WorkItems;

public sealed class WorkItemViewState
{
    private readonly HashSet<Guid> _expandedNodeIds = [];

    public WorkItemViewContext Context { get; private set; } = WorkItemViewContext.Default;

    public IReadOnlySet<Guid> ExpandedNodeIds => _expandedNodeIds.ToHashSet();

    public bool IsExpanded(Guid nodeId) => _expandedNodeIds.Contains(nodeId);

    public void SetExpanded(Guid nodeId, bool expanded)
    {
        if (expanded)
            _expandedNodeIds.Add(nodeId);
        else
            _expandedNodeIds.Remove(nodeId);
    }

    public void SetScopeExpanded(IEnumerable<Guid> nodeIds, bool expanded)
    {
        foreach (var nodeId in nodeIds)
            SetExpanded(nodeId, expanded);
    }

    public void SetView(string view) =>
        Context = Context with { View = view };

    public void SetFilters(WorkItemStatus? status, WorkItemKind? kind) =>
        Context = Context with
        {
            StatusFilter = status,
            KindFilter = kind
        };

    public void SetSearchText(string searchText) =>
        Context = Context with { SearchText = searchText };

    public void SetSelectedItem(Guid? itemId) =>
        Context = Context with { SelectedItemId = itemId };
}

public sealed record WorkItemViewContext(
    string View,
    WorkItemStatus? StatusFilter,
    WorkItemKind? KindFilter,
    string SearchText,
    Guid? SelectedItemId)
{
    public static WorkItemViewContext Default { get; } = new("tree", null, null, "", null);
}
