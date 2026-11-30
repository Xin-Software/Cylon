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
        group.MapGet("/checkouts", (string commonDirectory, HttpContext context, ProjectRegistry registry) =>
            registry.FindCheckout(commonDirectory) is { } link ? (IResult)TypedResults.Ok(link)
                : ApiProblems.Create(context, 404, "checkout_not_found", "Checkout link not found."))
            .WithSummary("Resolve a checkout link")
            .WithDescription("Finds the project linked to a Git common directory.")
            .Produces<CheckoutLink>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapGet("/{id:guid}/checkouts", (Guid id, ProjectRegistry registry) => TypedResults.Ok(new CheckoutList(registry.ListCheckouts(id))))
            .WithSummary("List project checkout links")
            .WithDescription("Returns stored links without inspecting client files.")
            .Produces<CheckoutList>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapPut("/{id:guid}/checkouts", MoveCheckout)
            .WithSummary("Move a checkout link")
            .WithDescription("Replaces a linked common directory with a client-reported path.")
            .Accepts<MoveCheckoutRequest>("application/json")
            .Produces<CheckoutLink>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
        group.MapPost("/{id:guid}/checkouts", LinkCheckout)
            .WithSummary("Link a Git common directory to a project")
            .WithDescription("Links a client-reported Git common directory to an existing project.")
            .Produces<CheckoutLink>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .Accepts<CheckoutRequest>("application/json")
            .DescribeCallerAttribution();
        group.MapPost("/register-checkout", RegisterCheckout)
            .WithSummary("Register a checkout")
            .WithDescription("Reuses its project or creates a project and checkout link together.")
            .Accepts<RegisterCheckoutRequest>("application/json")
            .Produces<Project>()
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(415, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
        group.MapDelete("/{id:guid}", Unregister)
            .WithSummary("Unregister a project")
            .WithDescription("Removes the registration and checkout links while retaining project data.")
            .Accepts<UnregisterRequest>("application/json")
            .Produces(204)
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(415, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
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

    private static async Task<IResult> MoveCheckout(Guid id, HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<MoveCheckoutRequest>(context);
        if (request.Error is not null) return request.Error;
        var oldPath = request.Body?.OldCommonDirectory;
        var newPath = request.Body?.CommonDirectory;
        if (string.IsNullOrWhiteSpace(oldPath) || !Path.IsPathFullyQualified(oldPath)
            || string.IsNullOrWhiteSpace(newPath) || !Path.IsPathFullyQualified(newPath))
            return ApiProblems.Create(context, 400, "invalid_request", "Absolute Git common directories are required.");
        return registry.MoveCheckout(id, oldPath, newPath) switch
        {
            "ok" => TypedResults.Ok(new CheckoutLink(id, newPath)),
            "not_found" => ApiProblems.Create(context, 404, "checkout_not_found", "Checkout link not found."),
            _ => ApiProblems.Create(context, 409, "checkout_conflict", "The checkout is already linked.")
        };
    }

    private static async Task<IResult> LinkCheckout(Guid id, HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CheckoutRequest>(context);
        if (request.Error is not null) return request.Error;
        var path = request.Body?.CommonDirectory;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return ApiProblems.Create(context, 400, "invalid_request", "An absolute Git common directory is required.");
        if (!registry.List().Any(project => project.Id == id))
            return ApiProblems.Create(context, 404, "project_not_found", "Project not found.");
        return registry.LinkCheckout(id, path)
            ? TypedResults.Ok(new CheckoutLink(id, path))
            : ApiProblems.Create(context, 409, "checkout_conflict", "The checkout is already linked to another project.");
    }

    private static async Task<IResult> RegisterCheckout(HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<RegisterCheckoutRequest>(context);
        if (request.Error is not null) return request.Error;
        var path = request.Body?.CommonDirectory;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return ApiProblems.Create(context, 400, "invalid_request", "An absolute Git common directory is required.");
        return Respond(context, registry.RegisterCheckout(request.Body?.Name, path));
    }

    private static async Task<IResult> Unregister(Guid id, HttpContext context, ProjectRegistry registry)
    {
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<UnregisterRequest>(context);
        if (request.Error is not null) return request.Error;
        return registry.Unregister(id) ? TypedResults.NoContent()
            : ApiProblems.Create(context, 404, "project_not_found", "Project not found.");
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

    private sealed record RegisterCheckoutRequest([property: Required] string? Name, [property: Required] string? CommonDirectory, [property: Required] CallerAttributionRequest? Attribution);
    private sealed record UnregisterRequest([property: Required] CallerAttributionRequest? Attribution);
    private sealed record CheckoutList(IReadOnlyList<CheckoutLink> Items);
    private sealed record MoveCheckoutRequest([property: Required] string? OldCommonDirectory, [property: Required] string? CommonDirectory, [property: Required] CallerAttributionRequest? Attribution);
    private sealed record CheckoutRequest([property: Required] string? CommonDirectory, [property: Required] CallerAttributionRequest? Attribution);
    private sealed record ProjectList(IReadOnlyList<Project> Items);
    private sealed record NameRequest([property: Required] string? Name, [property: Required] CallerAttributionRequest? Attribution);
}
