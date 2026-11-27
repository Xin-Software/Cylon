using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Domain.Projects;
using Cylon.Infrastructure;
using Xin.Libs.Results;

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
            .Produces<Project>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
        group.MapPut("/{id:guid}/name", Rename)
            .WithSummary("Rename a project")
            .WithDescription("Changes the name and slug while preserving the project ID.")
            .Accepts<NameRequest>("application/json")
            .Produces<Project>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
    }

    private static async Task<IResult> Create(HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<NameRequest>(context);
        return request.Error ?? Respond(context, registry.Create(request.Body?.Name));
    }

    private static async Task<IResult> Rename(Guid id, HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<NameRequest>(context);
        return request.Error ?? Respond(context, registry.Rename(id, request.Body?.Name));
    }

    private static IResult Respond(HttpContext context, Result<Project> result)
    {
        if (result.IsSuccess) return TypedResults.Ok(result.Value);
        return result.Error switch
        {
            ProjectSlugConflictError => ApiProblems.Create(context, 409, "slug_conflict", result.Error.Message),
            NotFoundError => ApiProblems.Create(context, 404, "project_not_found", result.Error.Message),
            _ => ApiProblems.Create(context, 400, "invalid_request", result.Error!.Message)
        };
    }

    private sealed record ProjectList(IReadOnlyList<Project> Items);
    private sealed record NameRequest([property: Required] string? Name, [property: Required] CallerAttributionRequest? Attribution);
}
