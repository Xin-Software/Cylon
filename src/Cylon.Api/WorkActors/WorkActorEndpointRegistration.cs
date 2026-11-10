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
        group.MapPost("/humans", CreateHuman)
            .WithName("CreateHumanWorkActor")
            .WithSummary("Provision an active human actor")
            .WithDescription("This operation is not idempotent. Do not retry an unknown outcome automatically.")
            .Accepts<CreateHumanRequest>("application/json")
            .Produces<WorkActorIdResponse>(StatusCodes.Status201Created)
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeClientHeader();
        group.MapGet("/{id:guid}", GetActor)
            .WithName("GetWorkActor")
            .WithSummary("Read a work actor")
            .Produces<WorkActorReadModel>()
            .WithDescription("Read the actor identity, kind, display name, profile, active state, and version.")
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
        return endpoints;
    }

    private static async Task<IResult> CreateHuman(HttpContext context, ICommandBus commands)
    {
        var request = await WorkItemEndpointSupport.ReadJsonAsync<CreateHumanRequest>(context);
        if (string.IsNullOrWhiteSpace(request?.DisplayName))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A nonblank display name is required.");
        var result = await commands.SendAsync<CreateWorkActorCommand, WorkActorIdResponse>(
            new CreateWorkActorCommand(request.DisplayName, null,
                WorkItemEndpointSupport.CreateMutationContext(context)), context.RequestAborted);
        return result.IsSuccessGetValue(out var actor)
            ? TypedResults.Created($"/api/work-actors/{actor.Id}", actor)
            : ApiProblems.FromError(context, result.Error, "work actor");
    }

    private static async Task<IResult> GetActor(Guid id, HttpContext context, IQueryBus queries)
    {
        var result = await queries.GetAsync<GetWorkActorQuery, WorkActorReadModel>(
            new GetWorkActorQuery(id), context.RequestAborted);
        return result.IsSuccessGetValue(out var actor)
            ? TypedResults.Ok(actor)
            : ApiProblems.FromError(context, result.Error, "work actor");
    }

    private sealed record CreateHumanRequest(string? DisplayName);
}
