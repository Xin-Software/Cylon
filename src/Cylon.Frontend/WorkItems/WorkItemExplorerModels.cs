namespace Cylon.Frontend.WorkItems;

public sealed record WorkItemExplorerGroup(
    Guid? PlanId,
    string Title,
    int DirectMatchCount,
    bool IsExpanded,
    IReadOnlyList<WorkItemExplorerRow> Rows);

public sealed record WorkItemExplorerRow(
    WorkItemTreeFilterEntry Entry,
    int SetSize,
    int Position,
    int DescendantCount,
    bool HasChildren,
    bool IsExpanded);
