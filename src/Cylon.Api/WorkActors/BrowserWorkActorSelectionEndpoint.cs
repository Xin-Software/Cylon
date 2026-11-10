using System.Text.Json;
using Cylon.Api.WorkItems;
using Cylon.Domain.WorkActors;
using Microsoft.AspNetCore.Builder;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkActors;

internal static class BrowserWorkActorSelectionEndpoint
{
    public static IEndpointRouteBuilder MapBrowserWorkActorSelection(
        this IEndpointRouteBuilder endpoints,
        string repositoryConfigPath)
    {
        var group = endpoints.MapGroup("/api/work-actors").WithTags("Work actors");
        group.MapGet("/browser", (HttpContext context, LocalActorIds actors) =>
                GetSelection(context, repositoryConfigPath, actors))
            .WithName("GetBrowserWorkActorSelection")
            .WithSummary("Inspect browser actor selection")
            .WithDescription("Read the persisted browser selection and the actor effective in this API process.")
            .Produces<BrowserWorkActorSelectionResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json");
        group.MapPut("/browser", (HttpContext context, IUnitOfWork unitOfWork,
                IStore<WorkActor, WorkActorId> actors, LocalActorIds currentActors) =>
                SetSelectionAsync(context, repositoryConfigPath, unitOfWork, actors, currentActors))
            .WithName("SetBrowserWorkActorSelection")
            .WithSummary("Select the browser actor")
            .WithDescription("Persist an active Human actor selection. Restart the API to apply it.")
            .Accepts<BrowserWorkActorSelectionRequest>("application/json")
            .Produces<BrowserWorkActorSelectionResponse>()
            .Produces<ApiProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json")
            .Produces<ApiProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")
            .DescribeClientHeader();
        return endpoints;
    }

    private static IResult GetSelection(
        HttpContext context,
        string repositoryConfigPath,
        LocalActorIds currentActors)
    {
        try
        {
            var selectedActorId = RepositoryLocalActorConfiguration.ReadBrowserActorId(repositoryConfigPath);
            return TypedResults.Ok(CreateResponse(selectedActorId, currentActors.Browser.Value));
        }
        catch (Exception exception) when (IsRepositoryConfigurationFailure(exception))
        {
            return ApiProblems.Create(context, StatusCodes.Status500InternalServerError,
                "repository_config_unavailable", "The repository actor configuration could not be read.");
        }
    }

    private static async Task<IResult> SetSelectionAsync(
        HttpContext context,
        string repositoryConfigPath,
        IUnitOfWork unitOfWork,
        IStore<WorkActor, WorkActorId> actors,
        LocalActorIds currentActors)
    {
        var request = await WorkItemEndpointSupport.ReadJsonAsync<BrowserWorkActorSelectionRequest>(context);
        if (request is null || request.ActorId == Guid.Empty)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_request", "A nonempty actorId GUID is required.");

        var loaded = await unitOfWork.ExecuteAsync(
            cancellationToken => actors.LoadAsync(new WorkActorId(request.ActorId), cancellationToken),
            context.RequestAborted);
        if (!loaded.IsSuccessGetValue(out var actor))
        {
            if (loaded.Error is NotFoundError)
                return ApiProblems.Create(context, StatusCodes.Status404NotFound,
                    "actor_not_found", "The selected work actor does not exist.");

            return ApiProblems.FromError(context, loaded.Error, "work actor");
        }

        if (actor.Kind != WorkActorKind.Human)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "actor_not_human", "The selected actor is not a Human.");
        if (!actor.IsActive)
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "actor_inactive", "The selected Human actor is inactive.");

        try
        {
            RepositoryLocalActorConfiguration.WriteBrowserActorId(repositoryConfigPath, actor.Id.Value);
        }
        catch (Exception exception) when (IsRepositoryConfigurationFailure(exception))
        {
            return ApiProblems.Create(context, StatusCodes.Status500InternalServerError,
                "repository_config_write_failed", "The browser actor selection could not be saved.");
        }

        return TypedResults.Ok(CreateResponse(actor.Id.Value, currentActors.Browser.Value));
    }

    private static BrowserWorkActorSelectionResponse CreateResponse(Guid? selectedActorId, Guid effectiveActorId) =>
        new(selectedActorId, effectiveActorId, selectedActorId is { } id && id != effectiveActorId);

    private static bool IsRepositoryConfigurationFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or NotSupportedException;
}

internal sealed record BrowserWorkActorSelectionRequest(Guid ActorId);

internal sealed record BrowserWorkActorSelectionResponse(
    Guid? BrowserActorId,
    Guid EffectiveActorId,
    bool RestartRequired);
