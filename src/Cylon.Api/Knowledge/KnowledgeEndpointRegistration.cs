using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Cylon.Application.Contracts.Knowledge;
using Cylon.Api.WorkItems;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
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
            .WithSummary("Import the configured knowledge bundle")
            .WithDescription("Import the configured local knowledge bundle and approved Markdown projections into the SQLite corpus. Send caller attribution; the optional confirm field does not change import behavior.")
            .Accepts<ImportKnowledgeRequest>("application/json")
            .Produces<KnowledgeImportResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeCallerAttribution();
        group.MapGet("/documents", (Delegate)(Func<HttpContext, Task<IResult>>)ListAsync)
            .WithName("ListKnowledgeDocuments")
            .WithSummary("List knowledge documents")
            .WithDescription("Browse the local corpus by optional path prefix. Use the snapshot-bound continuation token for the next page; pageSize defaults to 50.")
            .Produces<KnowledgeDocumentPage>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status500InternalServerError)
            .DescribeQueryParameters(
                StringQueryParameter("pathPrefix", false, "Limit results to references under this path prefix."),
                IntegerQueryParameter("pageSize", false, "Maximum number of documents to return.", 50),
                StringQueryParameter("continuationToken", false, "Continue from a previous page in the same corpus snapshot."));
        group.MapGet("/documents/by-reference", (Delegate)(Func<HttpContext, Task<IResult>>)GetAsync)
            .WithName("GetKnowledgeDocument")
            .WithSummary("Read a knowledge document")
            .WithDescription("Read the current or requested revision of a document. Optional line bounds return a range; pass its continuation token to read the next range from the same revision.")
            .Produces<KnowledgeDocumentReadModel>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status500InternalServerError)
            .DescribeKnowledgeETag("200")
            .DescribeQueryParameters(
                StringQueryParameter("reference", true, "Document reference to read."),
                IntegerQueryParameter("revision", false, "Specific stored revision; omit to read the current revision."),
                IntegerQueryParameter("firstLine", false, "First line in an optional one-based line range."),
                IntegerQueryParameter("lastLine", false, "Last line in an optional one-based line range."),
                StringQueryParameter("continuationToken", false, "Continue a range read from the same document revision."));
        group.MapPost("/search", (Delegate)(Func<HttpContext, Task<IResult>>)SearchAsync)
            .WithName("SearchKnowledge")
            .WithSummary("Search knowledge")
            .WithDescription("Search the local corpus using the supplied query. Literal and keyword modes do not require embeddings; semantic and hybrid modes use the configured local embedding model.")
            .Accepts<SearchKnowledgeQuery>("application/json")
            .Produces<KnowledgeSearchResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapPost("/relationships/query", (Delegate)(Func<HttpContext, Task<IResult>>)RelationshipsAsync)
            .WithName("GetKnowledgeRelationships")
            .WithSummary("Query knowledge relationships")
            .WithDescription("Read incoming, outgoing, or bidirectional relationship evidence for a reference. Use the continuation token to read the next page from the same snapshot.")
            .Accepts<GetKnowledgeRelationshipsQuery>("application/json")
            .Produces<KnowledgeRelationshipPage>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapPost("/relationships/history", (Delegate)(Func<HttpContext, Task<IResult>>)RelationshipHistoryAsync)
            .WithName("GetKnowledgeRelationshipHistory")
            .WithSummary("Read relationship history")
            .WithDescription("Read archived relationship evidence for a reference and direction. Use the continuation token to read the next page from the same snapshot.")
            .Accepts<GetKnowledgeRelationshipHistoryQuery>("application/json")
            .Produces<KnowledgeRelationshipHistoryPage>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapPost("/relationships/source-impact", (Delegate)(Func<HttpContext, Task<IResult>>)SourceImpactAsync)
            .WithName("GetKnowledgeSourceImpact")
            .WithSummary("Trace source impact")
            .WithDescription("Find direct relationship evidence for a source and bounded downstream review candidates. MaxDepth accepts values from zero through eight.")
            .Accepts<GetKnowledgeSourceImpactQuery>("application/json")
            .Produces<KnowledgeSourceImpactResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapPost("/relationships/path", (Delegate)(Func<HttpContext, Task<IResult>>)PathAsync)
            .WithName("GetKnowledgePath")
            .WithSummary("Find a knowledge relationship path")
            .WithDescription("Find a shortest evidence-bound path between two references. Direction, relation, and maximum depth constrain the search.")
            .Accepts<GetKnowledgePathQuery>("application/json")
            .Produces<KnowledgePathResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapPost("/relationships/shared-sources", (Delegate)(Func<HttpContext, Task<IResult>>)SharedSourcesAsync)
            .WithName("GetKnowledgeSharedSources")
            .WithSummary("Find concepts with shared sources")
            .WithDescription("Find other concepts that cite the same source as the supplied reference. Use the continuation token to read the next page from the same snapshot.")
            .Accepts<GetKnowledgeSharedSourcesQuery>("application/json")
            .Produces<KnowledgeSharedSourcePage>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeOriginHeader();
        group.MapGet("/documents/by-reference/revisions", (Delegate)(Func<HttpContext, Task<IResult>>)HistoryAsync)
            .WithName("GetKnowledgeHistory")
            .WithSummary("List knowledge document revisions")
            .WithDescription("List stored revisions and their audit metadata for a document reference.")
            .Produces<KnowledgeRevisionPage>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status500InternalServerError)
            .DescribeQueryParameters(StringQueryParameter("reference", true, "Document reference whose revisions to list."));
        group.MapPost("/concepts", (Func<HttpContext, Task<IResult>>)CreateConceptAsync)
            .WithName("CreateKnowledgeConcept")
            .WithSummary("Create a knowledge concept")
            .WithDescription("Create a concept from its reference, Markdown, concept type, lifecycle, optional metadata, and required caller attribution. The response includes the new document location and revision ETag.")
            .Accepts<CreateConceptRequest>("application/json")
            .Produces<KnowledgeDocumentWriteResponse>(StatusCodes.Status201Created)
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status500InternalServerError)
            .DescribeCallerAttribution()
            .DescribeKnowledgeETag("201", includeLocation: true);
        group.MapPut("/concepts/{id:guid}", (Func<Guid, HttpContext, Task<IResult>>)UpdateConceptAsync)
            .WithName("UpdateKnowledgeConcept")
            .WithSummary("Update a knowledge concept")
            .WithDescription("Update concept Markdown, type, lifecycle, supplied metadata, and caller attribution at the expected document revision. Metadata keys omitted from the request are retained. Send the quoted current revision in If-Match.")
            .Accepts<UpdateConceptRequest>("application/json")
            .Produces<KnowledgeDocumentWriteResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status412PreconditionFailed, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status428PreconditionRequired, StatusCodes.Status500InternalServerError)
            .DescribeCallerIfMatch("knowledge revision")
            .DescribeKnowledgeETag("200");
        group.MapPost("/concepts/{id:guid}/move", (Func<Guid, HttpContext, Task<IResult>>)MoveConceptAsync)
            .WithName("MoveKnowledgeConcept")
            .WithSummary("Move a knowledge concept")
            .WithDescription("Move a concept to a new reference while retaining its previous reference as an alias. Include caller attribution and send the quoted current revision in If-Match.")
            .Accepts<MoveConceptRequest>("application/json")
            .Produces<KnowledgeDocumentWriteResponse>()
            .DescribeErrors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status412PreconditionFailed, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status428PreconditionRequired, StatusCodes.Status500InternalServerError)
            .DescribeCallerIfMatch("knowledge revision")
            .DescribeKnowledgeETag("200");
        return group;
    }

    private static RouteHandlerBuilder DescribeErrors(this RouteHandlerBuilder endpoint, params int[] statusCodes)
    {
        foreach (var statusCode in statusCodes)
            endpoint.Produces<ApiProblemDetails>(statusCode, "application/problem+json");
        return endpoint;
    }

    private static RouteHandlerBuilder DescribeQueryParameters(
        this RouteHandlerBuilder endpoint,
        params OpenApiParameter[] parameters) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            foreach (var parameter in parameters)
                operation.Parameters.Add(parameter);
            return Task.CompletedTask;
        });

    private static OpenApiParameter StringQueryParameter(string name, bool required, string description) =>
        new()
        {
            Name = name,
            In = ParameterLocation.Query,
            Required = required,
            Description = description,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        };

    private static OpenApiParameter IntegerQueryParameter(
        string name,
        bool required,
        string description,
        int? defaultValue = null) =>
        new()
        {
            Name = name,
            In = ParameterLocation.Query,
            Required = required,
            Description = description,
            Schema = new OpenApiSchema
            {
                Type = JsonSchemaType.Integer,
                Format = "int32",
                Default = defaultValue is null ? null : System.Text.Json.Nodes.JsonValue.Create(defaultValue.Value)
            }
        };

    private static RouteHandlerBuilder DescribeKnowledgeETag(
        this RouteHandlerBuilder endpoint,
        string successStatus,
        bool includeLocation = false) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Responses ??= [];
            var response = operation.Responses.GetValueOrDefault(successStatus) as OpenApiResponse
                ?? new OpenApiResponse { Description = "Success" };
            response.Headers ??= new Dictionary<string, IOpenApiHeader>();
            operation.Responses[successStatus] = response;
            response.Headers.Add("ETag", new OpenApiHeader
            {
                Description = "Quoted positive revision of the returned knowledge document.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^\\\"[1-9][0-9]*\\\"$" }
            });
            if (includeLocation)
                response.Headers.Add("Location", new OpenApiHeader
                {
                    Description = "Relative URI of the created knowledge document.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" }
                });
            return Task.CompletedTask;
        });

    private static async Task<IResult> CreateConceptAsync(HttpContext context)
    {
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<CreateConceptRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Reference is null || request.Markdown is null || request.ConceptType is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A concept reference, Markdown, and type are required."));
        var command = new CreateKnowledgeConceptCommand(
            request.Reference,
            request.Markdown,
            request.Metadata ?? [],
            request.ConceptType,
            request.Lifecycle,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!));
        var result = await context.RequestServices.GetRequiredService<ICommandBus>()
            .SendAsync<CreateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(command, context.RequestAborted);
        if (!result.IsSuccess)
            return KnowledgeApiProblems.FromError(context, result.Error);
        context.Response.Headers.ETag = $"\"{result.Value!.Revision}\"";
        return TypedResults.Created(
            $"/api/knowledge/documents/by-reference?reference={Uri.EscapeDataString(result.Value.Reference)}",
            result.Value);
    }

    private static async Task<IResult> UpdateConceptAsync(Guid id, HttpContext context)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedRevision) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A knowledge document ID is required."));
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<UpdateConceptRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (request?.Markdown is null || request.ConceptType is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("Concept Markdown and type are required."));
        var command = new UpdateKnowledgeConceptCommand(
            id,
            expectedRevision,
            request.Markdown,
            request.Metadata ?? [],
            request.ConceptType,
            request.Lifecycle,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!));
        var result = await context.RequestServices.GetRequiredService<ICommandBus>()
            .SendAsync<UpdateKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(command, context.RequestAborted);
        if (!result.IsSuccess)
            return KnowledgeApiProblems.FromError(context, result.Error);
        context.Response.Headers.ETag = $"\"{result.Value!.Revision}\"";
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> MoveConceptAsync(Guid id, HttpContext context)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedRevision) is { } problem)
            return problem;
        if (id == Guid.Empty)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A knowledge document ID is required."));
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<MoveConceptRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var request = auditedRequest.Body;
        if (string.IsNullOrWhiteSpace(request?.NewReference))
            return KnowledgeApiProblems.FromError(context, Error.Validation("A new concept reference is required."));
        var command = new MoveKnowledgeConceptCommand(
            id,
            expectedRevision,
            request.NewReference,
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!));
        var result = await context.RequestServices.GetRequiredService<ICommandBus>()
            .SendAsync<MoveKnowledgeConceptCommand, KnowledgeDocumentWriteResponse>(command, context.RequestAborted);
        if (!result.IsSuccess)
            return KnowledgeApiProblems.FromError(context, result.Error);
        context.Response.Headers.ETag = $"\"{result.Value!.Revision}\"";
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> ImportAsync(HttpContext context)
    {
        var auditedRequest = await WorkItemEndpointSupport.ReadAuditedRequestAsync<ImportKnowledgeRequest>(context);
        if (auditedRequest.Error is not null)
            return auditedRequest.Error;
        var command = new ImportKnowledgeCommand(
            WorkItemEndpointSupport.CreateMutationContext(context, auditedRequest.Attribution!));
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
            || !TryNullableInteger(context, "lastLine", out var lastLine)
            || !TryQuery(context, "continuationToken", out var continuation))
            return KnowledgeApiProblems.FromError(context, Error.Validation("Knowledge read query parameters are invalid."));
        var query = new GetKnowledgeDocumentQuery(reference, revision, firstLine, lastLine, continuation);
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

    private static async Task<IResult> RelationshipHistoryAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<GetKnowledgeRelationshipHistoryQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON relationship history query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeRelationshipHistoryQuery, KnowledgeRelationshipHistoryPage>(
                query,
                context.RequestAborted);
        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : KnowledgeApiProblems.FromError(context, result.Error);
    }

    private static async Task<IResult> SourceImpactAsync(HttpContext context)
    {
        var query = await ReadJsonAsync<GetKnowledgeSourceImpactQuery>(context);
        if (query is null)
            return KnowledgeApiProblems.FromError(context, Error.Validation("A JSON source-impact query is required."));
        var result = await context.RequestServices.GetRequiredService<IQueryBus>()
            .GetAsync<GetKnowledgeSourceImpactQuery, KnowledgeSourceImpactResponse>(query, context.RequestAborted);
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

    private sealed record ImportKnowledgeRequest(
        bool? Confirm = null,
        [property: Required] CallerAttributionRequest? Attribution = null);
    private sealed record CreateConceptRequest(
        string? Reference,
        string? Markdown,
        Dictionary<string, JsonElement>? Metadata,
        string? ConceptType,
        KnowledgeLifecycle Lifecycle = KnowledgeLifecycle.Stable,
        [property: Required] CallerAttributionRequest? Attribution = null);
    private sealed record UpdateConceptRequest(
        string? Markdown,
        Dictionary<string, JsonElement>? Metadata,
        string? ConceptType,
        KnowledgeLifecycle Lifecycle,
        [property: Required] CallerAttributionRequest? Attribution = null);
    private sealed record MoveConceptRequest(
        string? NewReference,
        [property: Required] CallerAttributionRequest? Attribution = null);
}
