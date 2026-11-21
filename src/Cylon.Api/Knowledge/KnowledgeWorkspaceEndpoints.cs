using Cylon.Application.Contracts.Knowledge;
using Cylon.Infrastructure.Knowledge;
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
