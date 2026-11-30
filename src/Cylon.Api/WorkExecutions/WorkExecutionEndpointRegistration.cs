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
            .WithDescription("Start an attempt with caller attribution. Agent attribution requires nonblank provider and model values. Human attribution allows provider and model to be omitted or null. An agent can preserve the configured route in requestedModel. Human attribution does not accept execution model metadata. Supply the current item version in If-Match.")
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
            .WithDescription("Complete an attempt with separate caller attribution. Finish recording model evidence with optional actualModel. A confirmed modelMismatch blocks the item with the completed routed attempt and requires known actual model evidence. Other completions move to awaiting review.")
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

        group.MapPost("/{id}/executions/{executionId}/model-mismatch/recover", RecoverModelMismatch)
            .WithName("RecoverWorkExecutionModelMismatch")
            .WithSummary("Resolve a completed attempt's model mismatch")
            .WithDescription("Supply human caller attribution and the current item version in If-Match. Use retry to return the item to ready or review to restore the same attempt to awaiting review.")
            .Accepts<RecoverModelMismatchRequest>("application/json")
            .Produces<WorkExecutionIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch();

        group.MapPut("/{id}/executions/{executionId}/model", RecordModel)
            .WithName("RecordWorkExecutionModel")
            .WithSummary("Record the actual model for an open execution")
            .WithDescription("Record a known actual model reported by the harness for the current routed attempt. Supply the current item version in If-Match.")
            .Accepts<RecordWorkExecutionModelRequest>("application/json")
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
            .WithDescription("Read persisted attempts in attempt order, including legacy executor fields, separate caller claims, requested and actual model, outcome, and summary.")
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
            WorkItemEndpointSupport.CreateMutationContext(context, attribution), expectedVersion, request.RequestedModel);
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
        var requestedModel = ReadMetadataString(body, "requestedModel", out var requestedModelValid);
        if (!providerValid || !modelValid || !requestedModelValid
            || requestedModel is not null && string.IsNullOrWhiteSpace(requestedModel)
            || kind == AttributionKind.Agent
                && (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model))
            || kind == AttributionKind.Human
                && (provider is not null || model is not null || requestedModel is not null))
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
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CompleteWorkExecutionRequest>(
            context, (body, _) => ValidateActualModel(context, body, required: false));
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request is null
            || !WorkItemEndpointSupport.TryEnum<WorkExecutionOutcome>(request.Outcome, out var outcome)
            || string.IsNullOrWhiteSpace(request.Summary))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "A valid outcome and nonblank summary are required.");
        var command = new CompleteWorkExecutionCommand(id, executionId, outcome, request.Summary,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!), expectedVersion, request.ActualModel,
            request.ModelMismatch);
        var result = await commandBus.SendAsync<CompleteWorkExecutionCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> RecoverModelMismatch(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<RecoverModelMismatchRequest>(context);
        if (request.Error is not null)
            return request.Error;
        if (!WorkItemEndpointSupport.TryEnum<ModelMismatchRecoveryDecision>(request.Body?.Decision, out var decision))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "The recovery decision must be retry or review.");

        var command = new RecoverWorkExecutionModelMismatchCommand(id, executionId, decision,
            WorkItemEndpointSupport.CreateMutationContext(context, request.Attribution!), expectedVersion);
        var result = await commandBus.SendAsync<RecoverWorkExecutionModelMismatchCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> RecordModel(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<RecordWorkExecutionModelRequest>(
            context, (body, _) => ValidateActualModel(context, body, required: true));
        if (request.Error is not null)
            return request.Error;
        var command = new RecordWorkExecutionModelCommand(id, executionId, request.Body!.ActualModel!,
            WorkItemEndpointSupport.CreateMutationContext(context, request.Attribution!), expectedVersion);
        var result = await commandBus.SendAsync<RecordWorkExecutionModelCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static IResult? ValidateActualModel(HttpContext context, JsonElement body, bool required)
    {
        var actualModel = ReadMetadataString(body, "actualModel", out var valid);
        return valid && ((actualModel is null && !required)
                || (!string.IsNullOrWhiteSpace(actualModel) && actualModel != "unknown"))
            ? null
            : ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_execution_metadata",
                "Actual model evidence must name a known model.");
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
        string? Model = null,
        string? RequestedModel = null);

    private sealed record CompleteWorkExecutionRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] string? Outcome,
        [property: Required] string? Summary,
        string? ActualModel = null,
        bool ModelMismatch = false);

    private sealed record RecoverModelMismatchRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] string? Decision);

    private sealed record RecordWorkExecutionModelRequest(
        [property: Required] CallerAttributionRequest? Attribution,
        [property: Required] string? ActualModel);
}

internal sealed record WorkExecutionHistoryApiResponse(WorkExecutionReadModel[] Items);
