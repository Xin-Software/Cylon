using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.Plans;
using Microsoft.AspNetCore.Builder;
using Xin.Libs.Framework;
using Xin.Libs.Framework.Contracts;
using Xin.Libs.Results;

namespace Cylon.Api.Plans;

internal static class PlanEndpointSupport
{
    public static RouteHandlerBuilder DescribePlanMutation(this RouteHandlerBuilder endpoint) =>
        endpoint
            .Produces<PlanIdApiResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeCallerIfMatch("plan");

    public static IResult? ValidateMutation(HttpContext context, Guid id, out int expectedVersion)
    {
        var problem = WorkItemEndpointSupport.ValidateIfMatch(context, out expectedVersion);
        if (problem is not null)
            return problem;
        if (id == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "The plan ID must not be empty.");
        return null;
    }

    public static bool TryExpectedRevision(int? revision, out int expectedRevision)
    {
        expectedRevision = revision.GetValueOrDefault();
        return expectedRevision > 0;
    }

    public static async Task<IResult> SendMutationAsync<TCommand>(
        TCommand command,
        HttpContext context,
        ICommandBus commandBus)
        where TCommand : ICommand<PlanIdResponse>
    {
        var result = await commandBus.SendAsync<TCommand, PlanIdResponse>(command, context.RequestAborted);
        return result.IsSuccessGetValue(out var id)
            ? TypedResults.Ok(new PlanIdApiResponse(id.Id))
            : MutationError(context, result.Error);
    }

    private static IResult MutationError(HttpContext context, Error? error) =>
        ApiProblems.FromError(context, error, "plan");
}
