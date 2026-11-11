using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkExecutions;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkExecutions;

internal static class WorkExecutionEndpointRegistration
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/executions", Start)
            .WithName("StartWorkExecution")
            .WithSummary("Start a work item execution")
            .WithDescription("Start an attempt with caller attribution. Agent attribution requires nonblank provider and model values. Human attribution allows provider and model to be omitted or null. The API rejects any non-null provider or model value for human attribution. Supply the current item version in If-Match.")
            .Accepts<StartWorkExecutionRequest>("application/json")
            .Produces<WorkExecutionIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();

        group.MapPost("/{id}/executions/{executionId}/complete", Complete)
            .WithName("CompleteWorkExecution")
            .WithSummary("Complete a work item execution")
            .WithDescription("Complete an attempt with separate caller attribution. Every outcome moves the item to awaiting review.")
            .Accepts<CompleteWorkExecutionRequest>("application/json")
            .Produces<WorkExecutionIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();

        group.MapGet("/{id}/executions", GetHistory)
            .WithName("GetWorkExecutionHistory")
            .WithSummary("Read work item execution history")
            .WithDescription("Read persisted attempts in attempt order, including legacy executor fields, separate caller claims, outcome, and summary.")
            .Produces<WorkExecutionHistoryApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
    }

    private static async Task<IResult> Start(
        Guid id,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<StartWorkExecutionRequest>(
            context, (body, attribution) => ValidateStartMetadata(context, body, attribution.Kind));
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        var attribution = auditedRequest.Attribution!;
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");
        var command = new StartWorkExecutionCommand(id, request.Provider, request.Model,
            WorkItemEndpointSupport.CreateMutationContext(context, attribution), expectedVersion);
        var result = await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static IResult? ValidateStartMetadata(
        HttpContext context,
        JsonElement body,
        AttributionKind kind)
    {
        var provider = ReadMetadataString(body, "provider", out var providerValid);
        var model = ReadMetadataString(body, "model", out var modelValid);
        if (!providerValid || !modelValid
            || kind == AttributionKind.Agent
                && (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model))
            || kind == AttributionKind.Human
                && (provider is not null || model is not null))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_execution_metadata", "Execution provider and model must match the caller attribution kind.");

        return null;
    }

    private static string? ReadMetadataString(
        JsonElement body,
        string name,
        out bool valid)
    {
        var matches = body.EnumerateObject()
            .Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length > 1)
        {
            valid = false;
            return null;
        }

        if (matches.Length == 0 || matches[0].Value.ValueKind == JsonValueKind.Null)
        {
            valid = true;
            return null;
        }

        if (matches[0].Value.ValueKind == JsonValueKind.String)
        {
            valid = true;
            return matches[0].Value.GetString();
        }

        valid = false;
        return null;
    }

    private static async Task<IResult> Complete(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CompleteWorkExecutionRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request is null
            || !WorkItemEndpointSupport.TryEnum<WorkExecutionOutcome>(request.Outcome, out var outcome)
            || string.IsNullOrWhiteSpace(request.Summary))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "A valid outcome and nonblank summary are required.");
        var command = new CompleteWorkExecutionCommand(id, executionId, outcome, request.Summary,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), expectedVersion);
        var result = await commandBus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> GetHistory(Guid id, HttpContext context, IQueryBus queryBus)
    {
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");
        var result = await queryBus.GetAsync<GetWorkExecutionHistoryQuery, WorkExecutionReadModel[]>(
            new GetWorkExecutionHistoryQuery(id), context.RequestAborted);
        return result.IsSuccessGetValue(out var executions)
            ? TypedResults.Ok(new WorkExecutionHistoryApiResponse(executions))
            : ApiProblems.FromError(context, result.Error, "work item");
    }

    private sealed record StartWorkExecutionRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        string? Provider = null,
        string? Model = null);

    private sealed record CompleteWorkExecutionRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] string? Outcome,
        [property: Required] string? Summary);
}

internal sealed record WorkExecutionHistoryApiResponse(WorkExecutionReadModel[] Items);
