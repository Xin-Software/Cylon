using Cylon.Api.WorkItems;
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
            .WithDescription("Start an attempt for a ready or rejected work item. Supply its current version in If-Match.")
            .Accepts<StartWorkExecutionRequest>("application/json")
            .Produces<WorkExecutionIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();

        group.MapPost("/{id}/executions/{executionId}/complete", Complete)
            .WithName("CompleteWorkExecution")
            .WithSummary("Complete a work item execution")
            .WithDescription("Record a succeeded, failed, or abandoned attempt. Every outcome moves the item to awaiting review.")
            .Accepts<CompleteWorkExecutionRequest>("application/json")
            .Produces<WorkExecutionIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();

        group.MapGet("/{id}/executions", GetHistory)
            .WithName("GetWorkExecutionHistory")
            .WithSummary("Read work item execution history")
            .WithDescription("Read persisted attempts in attempt order, including executor identity, outcome, and summary.")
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
        var request = await WorkItemEndpointSupport.ReadJsonAsync<StartWorkExecutionRequest>(context);
        if (request is null)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A JSON request body is required.");
        var command = new StartWorkExecutionCommand(id, request.Provider, request.Model,
            WorkItemEndpointSupport.CreateMutationContext(context), expectedVersion);
        var result = await commandBus.SendAsync<StartWorkExecutionCommand, WorkExecutionIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var execution)
            ? TypedResults.Ok(execution)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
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
        var request = await WorkItemEndpointSupport.ReadJsonAsync<CompleteWorkExecutionRequest>(context);
        if (request is null
            || !WorkItemEndpointSupport.TryEnum<WorkExecutionOutcome>(request.Outcome, out var outcome)
            || string.IsNullOrWhiteSpace(request.Summary))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "A valid outcome and nonblank summary are required.");
        var command = new CompleteWorkExecutionCommand(id, executionId, outcome, request.Summary,
            WorkItemEndpointSupport.CreateMutationContext(context), expectedVersion);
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

    private sealed record StartWorkExecutionRequest(string? Provider, string? Model);
    private sealed record CompleteWorkExecutionRequest(string? Outcome, string? Summary);
}

internal sealed record WorkExecutionHistoryApiResponse(WorkExecutionReadModel[] Items);
