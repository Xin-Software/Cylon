using System.ComponentModel.DataAnnotations;
using System.Text;
using Cylon.Api.WorkItems;
using Cylon.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Cylon.Api.Projects;

internal static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects").WithTags("Projects");
        group.MapGet("", (ProjectRegistry registry) => TypedResults.Ok(new ProjectList(registry.List())))
            .WithSummary("List registered projects")
            .WithDescription("Returns registered project IDs, names, and slugs.")
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapPost("", Create)
            .WithSummary("Register a project")
            .WithDescription("Creates a project with a unique slug derived from its name.")
            .Accepts<NameRequest>("application/json")
            .Produces<ProjectRegistry.Project>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapPut("/{id:guid}/name", Rename)
            .WithSummary("Rename a project")
            .WithDescription("Changes the name and slug while preserving the project ID.")
            .Accepts<NameRequest>("application/json")
            .Produces<ProjectRegistry.Project>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
    }

    private static async Task<IResult> Create(HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<NameRequest>(context);
        if (request.Error is not null) return request.Error;
        if (!TryName(request.Body?.Name, out var name, out var slug))
            return ApiProblems.Create(context, 400, "invalid_request", "The name must produce a nonempty slug.");
        try { return TypedResults.Ok(registry.Create(name, slug)); }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        { return ApiProblems.Create(context, 409, "slug_conflict", "The project slug is already in use."); }
    }

    private static async Task<IResult> Rename(Guid id, HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<NameRequest>(context);
        if (request.Error is not null) return request.Error;
        if (!TryName(request.Body?.Name, out var name, out var slug))
            return ApiProblems.Create(context, 400, "invalid_request", "The name must produce a nonempty slug.");
        try
        {
            var project = registry.Rename(id, name, slug);
            return project is null ? ApiProblems.Create(context, 404, "project_not_found", "The project does not exist.") : TypedResults.Ok(project);
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == 2067)
        { return ApiProblems.Create(context, 409, "slug_conflict", "The project slug is already in use."); }
    }

    private static bool TryName(string? value, out string name, out string slug)
    {
        name = value?.Trim() ?? "";
        var builder = new StringBuilder();
        var separator = false;
        foreach (var character in name.ToLowerInvariant())
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (separator && builder.Length > 0) builder.Append('-');
                builder.Append(character);
                separator = false;
            }
            else separator = true;
        }
        slug = builder.ToString();
        return slug.Length > 0;
    }

    private sealed record ProjectList(IReadOnlyList<ProjectRegistry.Project> Items);

    private sealed record NameRequest([property: Required] string? Name, [property: Required] CallerAttributionRequest? Attribution);
}
