using Cylon.Application.Contracts.Knowledge;
using Cylon.Infrastructure.Knowledge;
using Cylon.Api.Projects;
using Cylon.Api.WorkItems;
using Cylon.Application.Auditing;
using System.ComponentModel.DataAnnotations;
using Microsoft.OpenApi;

namespace Cylon.Api.Knowledge;

internal static class KnowledgeWorkspaceEndpoints
{
    public static void RequireWorkspace(this RouteGroupBuilder group)
    {
        group.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = KnowledgeWorkspaceIdentity.Header,
                In = ParameterLocation.Header,
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
                Description = "The registered ID of the branch-bound knowledge workspace."
            });
            return Task.CompletedTask;
        });
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var headers = context.Request.Headers[KnowledgeWorkspaceIdentity.Header];
            if (headers.Count != 1 || !Guid.TryParseExact(headers[0], "D", out var id))
                return KnowledgeApiProblems.Create(context, 400, "invalid_workspace", "Supply one registered workspace ID.");

            var registry = context.RequestServices.GetRequiredService<KnowledgeWorkspaceRegistry>();
            var central = context.RequestServices.GetService<CentralKnowledgeWorkspaces>();
            if (central != null)
            {
                var project = context.RequestServices.GetRequiredService<ProjectSelection>().ProjectId;
                var selected = central.Resolve(project, id);
                if (selected == null)
                    return KnowledgeApiProblems.Create(context, 404, "unknown_workspace", "The knowledge workspace is unknown.");
                context.RequestServices.GetRequiredService<KnowledgeWorkspaceSelection>().Workspace = selected.AsWorkspace();
                return await next(invocation);
            }
            try
            {
                var workspace = registry.Resolve(id);
                if (workspace is null)
                    return KnowledgeApiProblems.Create(context, 404, "unknown_workspace", "The knowledge workspace is unknown.");
                if (context.RequestServices.GetRequiredService<KnowledgeWorkspaceAccess>().NeedsCutover())
                    return KnowledgeApiProblems.Create(context, 409, "knowledge_cutover_required",
                        "Migrate, commit and verify the legacy knowledge corpus. Then run cylon knowledge cutover.");
                if (!File.Exists(workspace.DatabasePath))
                    KnowledgeWorkspaceBootstrap.Initialize(registry, id);
                context.RequestServices.GetRequiredService<KnowledgeWorkspaceSelection>().Workspace = workspace;
            }
            catch (WorkspaceBranchException exception)
            {
                return KnowledgeApiProblems.Create(context, 409, "workspace_branch_mismatch", exception.Message);
            }
            return await next(invocation);
        });
    }

    public static void MapCentralKnowledgeWorkspaces(this IEndpointRouteBuilder endpoints)
    {
        var sync = endpoints.MapGroup("/api/knowledge");
        sync.RequireWorkspace();
        sync.MapPost("/sync", async (HttpContext context, KnowledgeWorkspaceSelection selection) =>
        {
            var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SyncRequest>(context);
            if (request.Error != null) return request.Error;
            if (request.Body?.Events is null)
                return KnowledgeApiProblems.Create(context, 400, "invalid_knowledge_events", "Supply an event array.");
            try
            {
                return Results.Ok(CentralKnowledgeSync.Reconcile(selection.Workspace!, request.Body.Events));
            }
            catch (InvalidDataException exception)
            {
                return KnowledgeApiProblems.Create(context, 400, "invalid_knowledge_events", exception.Message);
            }
        }).WithSummary("Reconcile knowledge events")
            .WithDescription("Imports committed events and returns retained events, conflicts, referenced source paths, and an event snapshot token.")
            .Accepts<SyncRequest>("application/json").Produces<CentralKnowledgeSyncResult>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json").DescribeCallerAttribution();
        sync.MapPost("/sync/complete", async (HttpContext context, KnowledgeWorkspaceSelection selection, CentralKnowledgeWorkspaces registry) =>
        {
            var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CompleteSyncRequest>(context);
            if (request.Error != null) return request.Error;
            var snapshot = request.Body?.Snapshot;
            if (string.IsNullOrWhiteSpace(snapshot))
                return KnowledgeApiProblems.Create(context, 400, "invalid_knowledge_snapshot", "Supply the reconciled event snapshot.");
            var sources = request.Body?.Sources;
            if (sources == null || sources.Any(source => source == null || string.IsNullOrWhiteSpace(source.Path) || source.Content == null
                || source.State is not ("current" or "missing" or "unavailable")
                || (source.State == "current" ? source.Content.Contains('\0') : source.Content.Length != 0)))
                return KnowledgeApiProblems.Create(context, 400, "invalid_knowledge_sources", "Supply valid repository source states.");
            try
            {
                if (!CentralKnowledgeSync.TryComplete(selection.Workspace!, snapshot, sources))
                    return KnowledgeApiProblems.Create(context, 409, "knowledge_snapshot_changed",
                        "Knowledge events changed before export completed. Run 'cylon workspace' again.");
            }
            catch (InvalidDataException exception)
            {
                return KnowledgeApiProblems.Create(context, 409, "knowledge_sources_changed", exception.Message);
            }
            registry.RecordSynchronization(selection.Workspace!.Id);
            return Results.NoContent();
        }).WithSummary("Record a successful knowledge synchronization")
            .WithDescription("Updates source search and freshness if the exported event snapshot remains current.")
            .Accepts<CompleteSyncRequest>("application/json").Produces(204)
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json").DescribeCallerAttribution();
        sync.MapPost("/sync/resolve", async (HttpContext context, KnowledgeWorkspaceSelection selection) =>
        {
            var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<ResolveSyncRequest>(context);
            if (request.Error != null) return request.Error;
            if (string.IsNullOrWhiteSpace(request.Body?.ChosenLeaf))
                return KnowledgeApiProblems.Create(context, 400, "invalid_knowledge_events", "Supply the chosen leaf.");
            try { return Results.Ok(CentralKnowledgeSync.Resolve(selection.Workspace!, request.Body.ChosenLeaf)); }
            catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
            { return KnowledgeApiProblems.Create(context, 409, "knowledge_conflict", exception.Message); }
        }).WithSummary("Resolve a knowledge event conflict")
            .WithDescription("Selects one conflicted leaf and joins all current leaves for its document.")
            .Accepts<ResolveSyncRequest>("application/json").Produces<CentralKnowledgeSyncResult>()
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json").DescribeCallerAttribution();
        endpoints.MapGet("/api/workspaces", (ProjectSelection project, CentralKnowledgeWorkspaces registry) =>
            TypedResults.Ok(new WorkspaceList(registry.List(project.ProjectId).Select(item => new WorkspaceResponse(item.Id, item.Branch, item.LastSynchronizedAt)).ToArray())))
            .WithSummary("List initialized branch workspaces")
            .WithDescription("Returns initialized branch workspaces and their last completed synchronization times for the selected project.")
            .Produces<WorkspaceList>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        endpoints.MapPost("/api/workspaces", async (HttpContext context, ProjectSelection project, CentralKnowledgeWorkspaces registry) =>
        {
            var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<RegisterWorkspaceRequest>(context);
            if (request.Error != null) return request.Error;
            if (string.IsNullOrWhiteSpace(request.Body?.Branch))
                return KnowledgeApiProblems.Create(context, 400, "invalid_branch", "Supply a named branch.");
            var workspace = registry.Register(project.ProjectId, request.Body.Branch);
            return TypedResults.Ok(new WorkspaceResponse(workspace.Id, workspace.Branch, workspace.LastSynchronizedAt));
        }).WithSummary("Initialize a named branch workspace")
            .WithDescription("Creates or returns the workspace for the selected project and branch name.")
            .Accepts<RegisterWorkspaceRequest>("application/json")
            .Produces<WorkspaceResponse>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerAttribution();
    }

    private sealed record CompleteSyncRequest([property: Required] string? Snapshot, [property: Required] KnowledgeRepositorySource[]? Sources, [property: Required] CallerAttributionRequest? Attribution);
    private sealed record ResolveSyncRequest([property: Required] string ChosenLeaf, [property: Required] CallerAttributionRequest? Attribution);
    private sealed record SyncRequest([property: Required] KnowledgeEventFile[] Events, [property: Required] CallerAttributionRequest? Attribution);

    private sealed record WorkspaceResponse(Guid Id, string Branch, DateTimeOffset? LastSynchronizedAt);
    private sealed record WorkspaceList(WorkspaceResponse[] Items);
    private sealed record RegisterWorkspaceRequest([property: Required] string? Branch, [property: Required] CallerAttributionRequest? Attribution);

    public static IResult GetMain(HttpContext context, KnowledgeWorkspaceRegistry registry)
    {
        try
        {
            return registry.Main is { } main
                ? TypedResults.Ok(new KnowledgeWorkspaceIdentity(main.Id))
                : KnowledgeApiProblems.Create(context, 404, "unknown_workspace", "Initialize the main knowledge workspace.");
        }
        catch (WorkspaceBranchException exception)
        {
            return KnowledgeApiProblems.Create(context, 409, "workspace_branch_mismatch", exception.Message);
        }
    }
}
