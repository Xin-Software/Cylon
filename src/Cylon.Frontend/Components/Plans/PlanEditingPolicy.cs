namespace Cylon.Frontend.Components.Plans;

internal static class PlanEditingPolicy
{
    public static bool CanEdit(bool isTerminal, bool hasConflict, bool refreshRequired) =>
        !isTerminal && !hasConflict && !refreshRequired;
}
