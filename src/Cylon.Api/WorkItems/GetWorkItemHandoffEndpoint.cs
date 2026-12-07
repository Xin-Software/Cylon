using Cylon.Application.Contracts.WorkItems;
using Cylon.Infrastructure;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class GetWorkItemHandoffEndpoint
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/{id}/handoff", Handle)
            .WithName("GetWorkItemHandoff")
            .WithSummary("Resolve the model route for work item handoff")
            .WithDescription("Uses the eligible item's saved difficulty and the current model routing settings. A null model uses the harness default.")
            .Produces<HandoffResponse>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(404, "application/problem+json")
            .Produces<ApiProblemDetails>(409, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeWorkItemETag();
    }

    private static async Task<IResult> Handle(
        Guid id, HttpContext context, IQueryBus queryBus, ModelRoutingSettingsStore store)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (id == Guid.Empty)
            return ApiProblems.Create(context, 400, "invalid_request", "The work item ID must not be empty.");

        var result = await queryBus.GetAsync<GetWorkItemQuery, WorkItemReadModel>(new(id), context.RequestAborted);
        if (!result.IsSuccessGetValue(out var item))
            return ApiProblems.FromError(context, result.Error);
        if (item.Status is not (WorkItemStatus.Ready or WorkItemStatus.Rejected) || item.CurrentExecutionId.HasValue)
            return ApiProblems.Create(context, 409, "handoff_ineligible",
                "Handoff requires a ready or rejected item without an active execution or pending review.");

        foreach (var dependencyId in item.Dependencies)
        {
            var dependencyResult = await queryBus.GetAsync<GetWorkItemQuery, WorkItemReadModel>(
                new(dependencyId), context.RequestAborted);
            if (!dependencyResult.IsSuccessGetValue(out var dependency))
                return ApiProblems.FromError(context, dependencyResult.Error);
            if (dependency.Status != WorkItemStatus.Done)
                return ApiProblems.Create(context, 409, "handoff_ineligible",
                    "Every work item dependency must be done before handoff.");
        }

        if (item.Difficulty is not { } difficulty)
            return ApiProblems.Create(context, 409, "difficulty_required", "Save the work item difficulty before handoff.");

        var snapshot = store.Read();
        var settings = snapshot.Settings;
        var model = difficulty switch
        {
            WorkItemDifficulty.Low => settings.Low,
            WorkItemDifficulty.Medium => settings.Medium,
            WorkItemDifficulty.High => settings.High,
            WorkItemDifficulty.VeryHigh => settings.VeryHigh,
            _ => throw new InvalidOperationException($"Unsupported work item difficulty: {difficulty}.")
        };

        context.Response.Headers.ETag = $"\"{item.Version}\"";
        return TypedResults.Ok(new HandoffResponse(model, model is not null && settings.StrictModelEnforcement, snapshot.Version));
    }

    private sealed record HandoffResponse(string? Model, bool StrictModelEnforcement, string RoutingVersion);
}
