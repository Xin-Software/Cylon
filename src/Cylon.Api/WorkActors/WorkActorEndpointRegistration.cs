using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.WorkActors;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkActors;

internal static class WorkActorEndpointRegistration
{
    public static IEndpointRouteBuilder MapWorkActorsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/work-actors").WithTags("Work actors");
        group.MapPost("/humans", Retired)
            .WithName("RetiredCreateHumanWorkActor")
            .WithSummary("Retired human provisioning endpoint")
            .WithDescription(
                "Human provisioning is retired. This route returns 410 actor_api_retired. "
                + "Unsafe API requests still require a matching Origin and JSON content type.")
            .Produces<ApiProblemDetails>(StatusCodes.Status410Gone, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeOriginHeader();
        group.MapGet("/{id:guid}", GetActor)
            .WithName("GetWorkActor")
            .WithSummary("Read a work actor")
            .Produces<WorkActorReadModel>()
            .WithDescription("Read the actor identity, kind, display name, profile, active state, and version.")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
        group.MapGet("/browser", Retired)
            .WithName("RetiredGetBrowserWorkActorSelection")
            .WithSummary("Retired browser actor selection read")
            .WithDescription("Browser actor selection is retired. This route returns 410 actor_api_retired.")
            .Produces<ApiProblemDetails>(StatusCodes.Status410Gone, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
        group.MapPut("/browser", Retired)
            .WithName("RetiredSetBrowserWorkActorSelection")
            .WithSummary("Retired browser actor selection write")
            .WithDescription(
                "Browser actor selection is retired. This route returns 410 actor_api_retired. "
                + "Unsafe API requests still require a matching Origin and JSON content type.")
            .Produces<ApiProblemDetails>(StatusCodes.Status410Gone, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeOriginHeader();
        return endpoints;
    }

    private static IResult Retired(HttpContext context) =>
        ApiProblems.Create(context, StatusCodes.Status410Gone, "actor_api_retired",
            "Work actor provisioning and browser selection are retired.");

    private static async Task<IResult> GetActor(Guid id, HttpContext context, IQueryBus queries)
    {
        var result = await queries.GetAsync<GetWorkActorQuery, WorkActorReadModel>(
            new GetWorkActorQuery(id), context.RequestAborted);
        return result.IsSuccessGetValue(out var actor)
            ? TypedResults.Ok(actor)
            : ApiProblems.FromError(context, result.Error, "work actor");
    }
}
