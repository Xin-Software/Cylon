using Cylon.Api.WorkItems;
using Cylon.Infrastructure;

namespace Cylon.Api.Projects;

// One instance belongs to one request. Persistence can consume the selected ID.
public sealed class ProjectSelection
{
    public const string Header = "X-Cylon-Project";
    public Guid ProjectId { get; internal set; }
}

internal sealed class ProjectSelectionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ProjectRegistry registry, ProjectSelection selection)
    {
        if (!IsProjectScoped(context.Request.Path))
        {
            await next(context);
            return;
        }

        var values = context.Request.Headers[ProjectSelection.Header];
        if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out var id) || id == Guid.Empty)
        {
            await ApiProblems.Create(context, 400, "invalid_project", "Supply one registered project ID.").ExecuteAsync(context);
            return;
        }
        if (!registry.List().Any(project => project.Id == id))
        {
            await ApiProblems.Create(context, 404, "project_not_found", "Project not found.").ExecuteAsync(context);
            return;
        }

        selection.ProjectId = id;
        var path = context.Request.Path.Value!.TrimEnd('/');
        if ((context.Request.Path.StartsWithSegments("/api/knowledge") ||
             context.Request.Path.StartsWithSegments("/api/workspaces") ||
             context.Request.Path.StartsWithSegments("/api/plans") ||
             context.Request.Path.StartsWithSegments("/api/work-items")) &&
            !path.EndsWith("/handoff", StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith("/block-routing", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }
        // Other routes still use shared persistence or shared notifications.
        await ApiProblems.Create(context, 503, "project_storage_unavailable", "Project storage is not available.",
            $"Project {selection.ProjectId:D} cannot use shared storage.").ExecuteAsync(context);
    }

    internal static bool IsProjectScoped(PathString path) =>
        path.StartsWithSegments("/api/plans") ||
        path.StartsWithSegments("/api/work-items") ||
        path.StartsWithSegments("/api/work-actors") ||
        path.StartsWithSegments("/api/knowledge") ||
        path.StartsWithSegments("/api/workspaces") ||
        path.StartsWithSegments("/api/settings/model-routing");
}
