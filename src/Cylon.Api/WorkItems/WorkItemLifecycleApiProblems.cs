using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class WorkItemLifecycleApiProblems
{
    public static IResult FromError(HttpContext context, Error? error) => error switch
    {
        NotFoundError { ResourceName: var execution } when execution.StartsWith("WorkExecution with ID ", StringComparison.Ordinal) =>
            ApiProblems.FromError(context, error, "work execution"),
        _ => ApiProblems.FromError(context, error)
    };
}
