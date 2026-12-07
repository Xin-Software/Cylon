using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Cylon.Api.WorkItems;
using Cylon.Application.Contracts.ModelRouting;
using Cylon.Infrastructure;

namespace Cylon.Api.ModelRouting;

internal static class ModelRoutingEndpoints
{
    public static void MapModelRoutingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/settings/model-routing").WithTags("Model routing");
        group.MapGet("", Read)
            .WithName("GetModelRoutingSettings")
            .WithSummary("Read model routes and enforcement settings")
            .WithDescription("Returns the current routes, strict enforcement setting, and ETag. An unset route uses the harness default.")
            .Produces<ModelRoutingSettings>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapPut("", Update)
            .WithName("SetModelRoutingSettings")
            .WithSummary("Replace model routes and enforcement settings")
            .WithDescription("Provide the current ETag in If-Match. A null or blank model clears its route.")
            .Accepts<SettingsRequest>("application/json")
            .Produces<ModelRoutingSettings>()
            .Produces<ApiProblemDetails>(412, "application/problem+json")
            .Produces<ApiProblemDetails>(415, "application/problem+json")
            .Produces<ApiProblemDetails>(428, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerIfMatch("model routing settings");
    }

    private static IResult Read(HttpContext context, ModelRoutingSettingsStore store)
    {
        try
        {
            return Respond(context, store.Read());
        }
        catch (InvalidDataException exception)
        {
            return ApiProblems.Create(context, 500, "invalid_model_routing_settings", exception.Message);
        }
    }

    private static async Task<IResult> Update(HttpContext context, ModelRoutingSettingsStore store)
    {
        if (ValidateSettingsIfMatch(context, out var expectedVersion) is { } problem)
            return problem;

        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SettingsRequest>(context);
        if (request.Error is not null)
            return request.Error;
        if (request.Body is not { StrictModelEnforcement: { } strict } body)
            return ApiProblems.Create(context, 400, "invalid_request", "Set strict model enforcement to true or false.");

        var settings = new ModelRoutingSettings(
            Normalize(body.Low), Normalize(body.Medium), Normalize(body.High), Normalize(body.VeryHigh), strict);
        var result = store.Update(settings, expectedVersion, request.Attribution!);
        return result is null
            ? ApiProblems.Create(context, 412, "stale_version", "The model routing settings changed.")
            : Respond(context, result);
    }

    private static IResult Respond(HttpContext context, ModelRoutingSettingsStore.Snapshot snapshot)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ETag = $"\"{snapshot.Version}\"";
        return TypedResults.Ok(snapshot.Settings);
    }

    private static IResult? ValidateSettingsIfMatch(HttpContext context, out string expectedVersion)
    {
        expectedVersion = string.Empty;
        if (!context.Request.Headers.TryGetValue("If-Match", out var values) || values.Count != 1)
            return ApiProblems.Create(context, 428, "precondition_required", "A current routing ETag is required.");

        var value = values[0];
        if (value is null || value.Length != 66 || value[0] != '"' || value[^1] != '"'
            || !value.AsSpan(1, 64).ToString().All(Uri.IsHexDigit))
            return ApiProblems.Create(context, 400, "invalid_precondition", "The routing ETag is invalid.");

        expectedVersion = value[1..^1].ToLowerInvariant();
        return null;
    }

    private static string? Normalize(string? model) => string.IsNullOrWhiteSpace(model) ? null : model.Trim();

    private sealed record SettingsRequest(
        string? Low,
        string? Medium,
        string? High,
        string? VeryHigh,
        [property: Required] bool? StrictModelEnforcement,
        [property: Required] CallerAttributionRequest? Attribution);
}
