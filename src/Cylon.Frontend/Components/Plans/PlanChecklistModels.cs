namespace Cylon.Frontend.Components.Plans;

public sealed record ChecklistItemTextChange(Guid ItemId, string Text);
public sealed record ChecklistItemStateChange(Guid ItemId, bool IsChecked);
public sealed record ChecklistItemMove(Guid ItemId, int Direction);
