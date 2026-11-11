using Cylon.Api.WorkItems;
using Cylon.Application.Knowledge;
using Xin.Libs.Results;

namespace Cylon.Api.Knowledge;

internal static class KnowledgeApiProblems
{
    public static IResult FromError(HttpContext context, Error? error) =>
        error switch
        {
            KnowledgeImportCapacityError => Create(
                context, StatusCodes.Status429TooManyRequests, "knowledge_import_capacity",
                "The pending knowledge import capacity is exhausted."),
            ValidationError validation => Create(
                context, StatusCodes.Status400BadRequest, "invalid_knowledge_request",
                "The knowledge request is invalid.", validation.Message),
            NotFoundError => Create(
                context, StatusCodes.Status404NotFound, "knowledge_not_found",
                "The requested knowledge document was not found."),
            ConcurrencyError => Create(
                context, StatusCodes.Status412PreconditionFailed, "stale_knowledge_revision",
                "The knowledge document has changed since it was read."),
            BusinessRuleViolationError business => Create(
                context, StatusCodes.Status409Conflict, "knowledge_conflict",
                "The knowledge operation conflicts with current state.", business.Message),
            _ => Create(
                context, StatusCodes.Status500InternalServerError, "knowledge_error",
                "The knowledge operation could not be completed.")
        };

    internal static IResult Create(HttpContext context, int status, string code, string title, string? detail = null) =>
        TypedResults.Json(
            new ApiProblemDetails
            {
                Type = $"https://cylon.local/problems/{code}",
                Status = status,
                Title = title,
                Detail = detail,
                Code = code,
                TraceId = context.TraceIdentifier
            },
            contentType: "application/problem+json",
            statusCode: status);
}
