using Microsoft.AspNetCore.Mvc;
using Xin.Libs.Results;

namespace Cylon.Api.WorkItems;

internal static class ApiProblems
{
    public static IResult FromError(HttpContext context, Error? error, string resource = "work item") =>
        error switch
        {
            ValidationError validation => Create(
                context,
                StatusCodes.Status400BadRequest,
                "invalid_request",
                "The request is invalid.",
                validation.Message),
            BusinessRuleViolationError business => Create(
                context,
                StatusCodes.Status409Conflict,
                "business_rule_violation",
                $"The requested change conflicts with {resource} rules.",
                business.Message),
            NotFoundError => Create(
                context,
                StatusCodes.Status404NotFound,
                "not_found",
                $"The requested {resource} was not found."),
            ConcurrencyError => Create(
                context,
                StatusCodes.Status412PreconditionFailed,
                "stale_version",
                "The work item has changed since it was read."),
            _ => Create(
                context,
                StatusCodes.Status500InternalServerError,
                "internal_error",
                "The server could not complete the request.")
        };

    public static IResult Create(
        HttpContext context,
        int statusCode,
        string code,
        string title,
        string? detail = null)
    {
        var problem = new ApiProblemDetails
        {
            Type = $"https://cylon.local/problems/{code}",
            Status = statusCode,
            Title = title,
            Detail = detail,
            Code = code,
            TraceId = context.TraceIdentifier
        };
        return TypedResults.Json(
            problem,
            contentType: "application/problem+json",
            statusCode: statusCode);
    }
}
