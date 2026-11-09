using System.Globalization;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Api.WorkItems;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Xin.Libs.Framework;
using Xin.Libs.Results;

namespace Cylon.Api.Knowledge;

internal static class KnowledgeEndpointRegistration
{
    public static RouteGroupBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/knowledge").WithTags("Knowledge");
        group.MapPost("/imports", (Delegate)(Func<HttpContext, Task<IResult>>)ImportAsync)
            .WithName("ImportKnowledge")
            .Produces<KnowledgeImportResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        group.MapGet("/documents", (Delegate)(Func<HttpContext, Task<IResult>>)ListAsync)
            .WithName("ListKnowledgeDocuments")
            .Produces<KnowledgeDocumentPage>();
        group.MapGet("/documents/by-reference", (Delegate)(Func<HttpContext, Task<IResult>>)GetAsync)
            .WithName("GetKnowledgeDocument")
            .Produces<KnowledgeDocumentReadModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/search", (Delegate)(Func<HttpContext, Task<IResult>>)SearchAsync)
            .WithName("SearchKnowledge")
            .Produces<KnowledgeSearchResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        group.MapPost("/relationships/query", (Delegate)(Func<HttpContext, Task<IResult>>)RelationshipsAsync)
            .WithName("GetKnowledgeRelationships")
            .Produces<KnowledgeRelationshipPage>();
        group.MapPost("/relationships/path", (Delegate)(Func<HttpContext, Task<IResult>>)PathAsync)
            .WithName("GetKnowledgePath")
            .Produces<KnowledgePathResponse>();
        group.MapPost("/relationships/shared-sources", (Delegate)(Func<HttpContext, Task<IResult>>)SharedSourcesAsync)
            .WithName("GetKnowledgeSharedSources")
            .Produces<KnowledgeSharedSourcePage>();
        group.MapGet("/documents/by-reference/revisions", (Delegate)(Func<HttpContext, Task<IResult>>)HistoryAsync)
            .WithName("GetKnowledgeHistory")
            .Produces<KnowledgeRevisionPage>();
        return group;
    }

    private static async Task<IResult> ImportAsync(HttpContext context)
    {
        if (!await HasJsonBodyAsync(context))
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON request body is required."));
        var command = new ImportKnowledgeCommand(WorkItemEndpointSupport.CreateMutationContext(context));
        var result = await context.RequestServices.GetRequiredService<ICommandBus>()
            .SendAsync<ImportKnowledgeCommand, KnowledgeImportResponse>(command, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> ListAsync(HttpContext context)
    {
        if (!TryQuery(context, "pathPrefix", out var prefix)
            || !TryQuery(context, "continuationToken", out var continuation)
            || !TryInteger(context, "pageSize", 50, out var pageSize))
            return KnowledgeApiProblems.FromError(context, Error.Validation("Knowledge list query parameters are invalid."));
        var query = new ListKnowledgeDocumentsQuery(prefix, pageSize, continuation);
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<ListKnowledgeDocumentsQuery, KnowledgeDocumentPage>(query, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> GetAsync(HttpContext context)
    {
        if (!TryQuery(context, "reference", out var reference)
            || string.IsNullOrWhiteSpace(reference)
            || !TryNullableInteger(context, "revision", out var revision)
            || !TryNullableInteger(context, "firstLine", out var firstLine)
            || !TryNullableInteger(context, "lastLine", out var lastLine))
            return KnowledgeApiProblems.FromError(context, Error.Validation("Knowledge read query parameters are invalid."));
        var query = new GetKnowledgeDocumentQuery(reference, revision, firstLine, lastLine);
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeDocumentQuery, KnowledgeDocumentReadModel>(query, context.RequestAborted);
        if (!result.IsSuccess)
            return KnowledgeApiProblems.FromError(context, result.Error);
        context.Response.Headers.ETag = $"\"{result.Value!.Revision}\"";
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> SearchAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<SearchKnowledgeQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON knowledge search query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<SearchKnowledgeQuery, KnowledgeSearchResponse>(query, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> RelationshipsAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<GetKnowledgeRelationshipsQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON relationship query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeRelationshipsQuery, KnowledgeRelationshipPage>(query, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> PathAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<GetKnowledgePathQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON knowledge path query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgePathQuery, KnowledgePathResponse>(query, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> SharedSourcesAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<GetKnowledgeSharedSourcesQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON shared-source query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeSharedSourcesQuery, KnowledgeSharedSourcePage>(query, context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> HistoryAsync(HttpContext context)
    {
        if (!TryQuery(context, "reference", out var reference) || string.IsNullOrWhiteSpace(reference))
            return KnowledgeApiProblems.FromError(context, Error.Validation("A knowledge reference is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeHistoryQuery, KnowledgeRevisionPage>(
                new GetKnowledgeHistoryQuery(reference),
                context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context)
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(
                context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions,
                context.RequestAborted);
        }
        catch (System.Text.Json.JsonException)
        {
            return default;
        }
        catch (BadHttpRequestException)
        {
            return default;
        }
    }

    private static async Task<bool> HasJsonBodyAsync(HttpContext context)
    {
        try
        {
            var value = await context.Request.ReadFromJsonAsync<ImportKnowledgeRequest>(
                cancellationToken: context.RequestAborted);
            return value is not null;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        catch (BadHttpRequestException)
        {
            return false;
        }
    }

    private static bool TryQuery(HttpContext context, string name, out string? value) =>
        WorkItemEndpointSupport.TrySingleQuery(context, name, out value);

    private static bool TryInteger(HttpContext context, string name, int defaultValue, out int value)
    {
        value = defaultValue;
        if (!TryQuery(context, name, out var text) || text is null)
            return true;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryNullableInteger(HttpContext context, string name, out int? value)
    {
        value = null;
        if (!TryQuery(context, name, out var text) || text is null)
            return text is null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            return false;
        value = parsed;
        return true;
    }

    private sealed record ImportKnowledgeRequest(bool? Confirm);
}
