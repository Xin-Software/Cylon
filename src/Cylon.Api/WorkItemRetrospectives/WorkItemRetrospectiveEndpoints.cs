using System.ComponentModel.DataAnnotations;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.WorkItemRetrospectives;
using Cylon.Application.WorkItemRetrospectives;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItemRetrospectives;

internal static class WorkItemRetrospectiveEndpoints
{
    public static void Map(RouteGroupBuilder workItems)
    {
        var group = workItems.MapGroup("/{id:guid}/retrospective");
        group.MapGet("", Read).WithName("GetWorkItemRetrospective")
            .WithSummary("Read a work item retrospective")
            .WithDescription("Read the lifecycle and report for a work item retrospective.")
            .Produces<WorkItemRetrospective>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
        group.MapPost("/start", Start).WithName("StartWorkItemRetrospective")
            .WithSummary("Record the start of a work item retrospective")
            .DescribeMutation<StartRequest>();
        group.MapPost("/complete", Complete).WithName("CompleteWorkItemRetrospective")
            .WithSummary("Record a completed work item retrospective and its report")
            .DescribeMutation<CompleteRequest>();
        group.MapPost("/fail", Fail).WithName("FailWorkItemRetrospective")
            .WithSummary("Record a failed work item retrospective")
            .DescribeMutation<FailRequest>();
    }

    private static RouteHandlerBuilder DescribeMutation<T>(this RouteHandlerBuilder builder) where T : class =>
        builder.WithDescription("Requires root caller attribution. The retrospective has its own lifecycle.")
            .Accepts<T>("application/json")
            .Produces<WorkItemRetrospective>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerAttribution();

    private static async Task<IResult> Read(Guid id, HttpContext context, WorkItemRetrospectiveService retrospectives) =>
        ToResponse(context, await retrospectives.ReadAsync(id, context.RequestAborted));

    private static async Task<IResult> Start(Guid id, HttpContext context, WorkItemRetrospectiveService retrospectives)
    {
        if (id == Guid.Empty)
            return InvalidId(context);
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<StartRequest>(context);
        return request.Error ?? ToResponse(context, await retrospectives.StartAsync(id, request.Body?.SelectionReasons,
            request.Attribution!, context.RequestAborted));
    }

    private static async Task<IResult> Complete(Guid id, HttpContext context, WorkItemRetrospectiveService retrospectives)
    {
        if (id == Guid.Empty)
            return InvalidId(context);
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CompleteRequest>(context);
        if (request.Error is not null)
            return request.Error;
        var report = request.Body is { Criteria: not null, MissingEvidence: not null } body
            ? new RetrospectiveReport(body.Criteria, body.MissingEvidence)
            : null;
        return ToResponse(context, await retrospectives.CompleteAsync(id, report, request.Attribution!,
            context.RequestAborted));
    }

    private static async Task<IResult> Fail(Guid id, HttpContext context, WorkItemRetrospectiveService retrospectives)
    {
        if (id == Guid.Empty)
            return InvalidId(context);
        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<FailRequest>(context);
        return request.Error ?? ToResponse(context, await retrospectives.FailAsync(id, request.Attribution!,
            context.RequestAborted));
    }

    private static IResult InvalidId(HttpContext context) =>
        ApiProblems.Create(context, StatusCodes.Status400BadRequest, "invalid_request", "The work item ID must not be empty.");

    private static IResult ToResponse(HttpContext context, Result<WorkItemRetrospective> result) =>
        result.IsSuccessGetValue(out var record) ? TypedResults.Ok(record) : ApiProblems.FromError(context, result.Error, "work item retrospective");

    private sealed record StartRequest([property: Required] string[]? SelectionReasons,
        [property: Required] CallerAttributionRequest? Attribution);

    private sealed record CompleteRequest([property: Required] RetrospectiveAssessment[]? Criteria,
        [property: Required] RetrospectiveEvidenceGap[]? MissingEvidence,
        [property: Required] CallerAttributionRequest? Attribution);

    private sealed record FailRequest([property: Required] CallerAttributionRequest? Attribution);
}
