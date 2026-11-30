namespace Cylon.Frontend.Components.Plans;

internal static class PlanEditorTabNavigation
{
    public static string? TargetFor(string activeTab, string key) => key switch
    {
        "ArrowLeft" or "ArrowRight" => activeTab == "content" ? "checklist" : "content",
        "Home" => "content",
        "End" => "checklist",
        _ => null
    };
}
