using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class WorkItemLifecycleApiProblems
{
    public static IResult FromError(HttpContext context, Error? error) => error switch
    {
        NotFoundError { ResourceName: var actor } when actor.StartsWith("WorkActor with ID ", StringComparison.Ordinal) =>
            ApiProblems.Create(context, StatusCodes.Status404NotFound, "configured_actor_missing",
                "The configured lifecycle actor does not exist.",
                "For browser requests, select an existing active Human at PUT /api/work-actors/browser, then restart the API. "
                + "For agent requests, configure Cylon:Api:AgentActorId with an existing actor and restart the API."),
        NotFoundError { ResourceName: var execution } when execution.StartsWith("WorkExecution with ID ", StringComparison.Ordinal) =>
            ApiProblems.FromError(context, error, "work execution"),
        _ => ApiProblems.FromError(context, error)
    };
}
