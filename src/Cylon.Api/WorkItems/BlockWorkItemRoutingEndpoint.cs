using System.ComponentModel.DataAnnotations;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Infrastructure;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class BlockWorkItemRoutingEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/block-routing", Handle)
            .WithName("BlockWorkItemRouting")
            .WithSummary("Block work item routing before dispatch")
            .WithDescription("Record a routing blocker on a ready or rejected item before dispatch. Supply its current version in If-Match.")
            .Accepts<BlockWorkItemRoutingRequest>("application/json")
            .Produces<WorkItemIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();
    }

    private static async Task<IResult> Handle(
        Guid id,
        HttpContext context,
        ICommandBus commandBus,
        ModelRoutingSettingsStore settings)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");

        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<BlockWorkItemRoutingRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;

        var request = auditedRequest.Body;
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");

        if (string.IsNullOrWhiteSpace(request.RoutingVersion))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A routing version is required.");

        var command = new BlockWorkItemRoutingCommand(
            id,
            request.RequestedModel ?? string.Empty,
            request.Harness ?? string.Empty,
            request.Reason ?? string.Empty,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!),
            expectedVersion);
        var response = await settings.WithVersionAsync<IResult>(request.RoutingVersion, async () =>
        {
            var result = await commandBus.SendAsync<BlockWorkItemRoutingCommand, WorkItemIdResponse>(
                command, context.RequestAborted);
            return result.IsSuccessGetValue(out var changedId)
                ? TypedResults.Ok(new WorkItemIdApiResponse(changedId.Id))
                : ApiProblems.FromError(context, result.Error);
        });
        return response ?? ApiProblems.Create(context, StatusCodes.Status412PreconditionFailed,
            "stale_routing_version", "Model routing settings changed after handoff.");
    }

    private sealed record BlockWorkItemRoutingRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] string? RequestedModel,
        [property: Required] string? Harness,
        [property: Required] string? Reason,
        [property: Required] string? RoutingVersion);
}
