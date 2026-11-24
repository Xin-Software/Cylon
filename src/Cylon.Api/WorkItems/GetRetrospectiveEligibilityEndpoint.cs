using Cylon.Application.Contracts.WorkItems;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class GetRetrospectiveEligibilityEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{id}/retrospective-eligibility", Handle)
            .WithName("GetRetrospectiveEligibility")
            .WithSummary("Evaluate work item retrospective eligibility")
            .WithDescription("Returns the selection result and reasons for the work item. Only Done items can be selected.")
            .Produces<RetrospectiveEligibilityResponse>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
    }

    private static async Task<IResult> Handle(Guid id, HttpContext context, IQueryBus queryBus)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (id == Guid.Empty)
            return ApiProblems.Create(context, 400, "invalid_request", "The work item ID must not be empty.");

        var result = await queryBus.GetAsync<GetRetrospectiveEligibilityQuery, RetrospectiveEligibilityResponse>(
            new(id), context.RequestAborted);
        return result.IsSuccessGetValue(out var eligibility)
            ? TypedResults.Ok(eligibility)
            : ApiProblems.FromError(context, result.Error);
    }
}
