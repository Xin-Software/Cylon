using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkReviews;

internal static class WorkReviewEndpointRegistration
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapPost("/{id}/executions/{executionId}/review/success", ReviewSuccess)
            .WithName("RecordSuccessfulWorkReview")
            .WithSummary("Review a successful execution")
            .WithDescription("Record one result for every criterion. Approval also requires a closed child hierarchy.")
            .Accepts<SuccessfulReviewRequest>("application/json")
            .Produces<WorkReviewIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();

        group.MapPost("/{id}/executions/{executionId}/review/failure", ReviewFailure)
            .WithName("RecordFailedWorkReview")
            .WithSummary("Review a failed execution")
            .WithDescription("Review a failed or abandoned execution. Choose unresolved with a recovery reason to block the item after execution. Retry and cancel are also supported. Decomposition uses the atomic recovery endpoint.")
            .Accepts<FailedReviewRequest>("application/json")
            .Produces<WorkReviewIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();

        group.MapPost("/{id}/executions/{executionId}/review/decompose", ReviewFailureAndDecompose)
            .WithName("RecordFailedWorkReviewAndDecompose")
            .WithSummary("Review and decompose a failed execution")
            .WithDescription("Record failed recovery and create its children and prerequisites in one transaction.")
            .Accepts<FailedReviewAndDecomposeRequest>("application/json")
            .Produces<WorkReviewIdResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeIfMatch();

        group.MapGet("/{id}/reviews", GetHistory)
            .WithName("GetWorkReviewHistory")
            .WithSummary("Read work item review history")
            .WithDescription("Read immutable criterion snapshots, reviewer attribution, verdicts, and recovery details.")
            .Produces<WorkReviewHistoryApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
    }

    private static async Task<IResult> ReviewSuccess(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var request = await WorkItemEndpointSupport.ReadJsonAsync<SuccessfulReviewRequest>(context);
        if (request?.CriterionResults is null || request.CriterionResults.Any(result => result is null))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "A criterion results array is required.");
        var criterionResults = request.CriterionResults.Select(result => result!).ToArray();
        var command = new RecordSuccessfulWorkReviewCommand(id, executionId, criterionResults,
            WorkItemEndpointSupport.CreateMutationContext(context), expectedVersion);
        var result = await commandBus.SendAsync<RecordSuccessfulWorkReviewCommand, WorkReviewIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var review)
            ? TypedResults.Ok(review)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> ReviewFailure(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var request = await WorkItemEndpointSupport.ReadJsonAsync<FailedReviewRequest>(context);
        if (request is null
            || !WorkItemEndpointSupport.TryEnum<WorkRecoveryDecision>(request.RecoveryDecision, out var decision)
            || decision == WorkRecoveryDecision.Decompose
            || string.IsNullOrWhiteSpace(request.Cause)
            || string.IsNullOrWhiteSpace(request.Recommendation))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "A supported recovery decision, cause, and recommendation are required.");
        var command = new RecordFailedWorkReviewCommand(id, executionId, decision, request.Cause,
            request.Recommendation, request.RecoveryReason, WorkItemEndpointSupport.CreateMutationContext(context),
            expectedVersion);
        var result = await commandBus.SendAsync<RecordFailedWorkReviewCommand, WorkReviewIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var review)
            ? TypedResults.Ok(review)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> ReviewFailureAndDecompose(
        Guid id,
        Guid executionId,
        HttpContext context,
        ICommandBus commandBus)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;
        if (id == Guid.Empty || executionId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item and execution IDs must not be empty.");
        var request = await WorkItemEndpointSupport.ReadJsonAsync<FailedReviewAndDecomposeRequest>(context);
        if (request?.Children is null || request.Children.Length == 0
            || request.Children.Any(child => child is null))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request",
                "At least one complete recovery child specification is required.");
        var command = new RecordFailedWorkReviewAndDecomposeCommand(id, executionId, request.Cause ?? string.Empty,
            request.Recommendation ?? string.Empty, request.RecoveryReason ?? string.Empty,
            request.ResolutionIsClear, request.Children, WorkItemEndpointSupport.CreateMutationContext(context),
            expectedVersion);
        var result = await commandBus.SendAsync<RecordFailedWorkReviewAndDecomposeCommand, WorkReviewIdResponse>(
            command, context.RequestAborted);
        return result.IsSuccessGetValue(out var review)
            ? TypedResults.Ok(review)
            : WorkItemLifecycleApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> GetHistory(Guid id, HttpContext context, IQueryBus queryBus)
    {
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");
        var result = await queryBus.GetAsync<GetWorkReviewHistoryQuery, WorkReviewReadModel[]>(
            new GetWorkReviewHistoryQuery(id), context.RequestAborted);
        return result.IsSuccessGetValue(out var reviews)
            ? TypedResults.Ok(new WorkReviewHistoryApiResponse(reviews))
            : ApiProblems.FromError(context, result.Error, "work item");
    }

    private sealed record SuccessfulReviewRequest(WorkReviewCriterionInput?[]? CriterionResults);
    private sealed record FailedReviewRequest(
        string? RecoveryDecision,
        string? Cause,
        string? Recommendation,
        string? RecoveryReason);
    private sealed record FailedReviewAndDecomposeRequest(
        string? Cause,
        string? Recommendation,
        string? RecoveryReason,
        bool ResolutionIsClear,
        WorkItemChildSpecification[]? Children);
}

internal sealed record WorkReviewHistoryApiResponse(WorkReviewReadModel[] Items);
