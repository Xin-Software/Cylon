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
            .WithSummary("Read workspace model routes and enforcement settings")
            .WithDescription("Returns the current routes, strict enforcement setting, and ETag. An unset route uses the harness default.")
            .Produces<ModelRoutingSettings>()
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json");
        group.MapPut("", Update)
            .WithName("SetModelRoutingSettings")
            .WithSummary("Replace workspace model routes and enforcement settings")
            .WithDescription("Provide the current ETag in If-Match. A null or blank model clears its route.")
            .Accepts<SettingsRequest>("application/json")
            .Produces<ModelRoutingSettings>()
            .Produces<ApiProblemDetails>(412, "application/problem+json")
            .Produces<ApiProblemDetails>(415, "application/problem+json")
            .Produces<ApiProblemDetails>(428, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .DescribeCallerIfMatch("model routing settings");
    }

    private static async Task<IResult> Read(HttpContext context, ModelRoutingSettingsStore store) =>
        Respond(context, await store.ReadAsync(context.RequestAborted));

    private static async Task<IResult> Update(HttpContext context, ModelRoutingSettingsStore store)
    {
        if (WorkItemEndpointSupport.ValidateIfMatch(context, out var expectedVersion) is { } problem)
            return problem;

        var request = await WorkItemEndpointSupport.ReadAuditedRequestAsync<SettingsRequest>(context);
        if (request.Error is not null)
            return request.Error;
        if (request.Body is not { StrictModelEnforcement: { } strict } body)
            return ApiProblems.Create(context, 400, "invalid_request", "Set strict model enforcement to true or false.");

        var settings = new ModelRoutingSettings(
            Normalize(body.Low), Normalize(body.Medium), Normalize(body.High), Normalize(body.VeryHigh), strict);
        var result = await store.UpdateAsync(settings, expectedVersion, context.RequestAborted);
        return result is null
            ? ApiProblems.Create(context, 412, "stale_version", "The model routing settings changed.")
            : Respond(context, result);
    }

    private static IResult Respond(HttpContext context, ModelRoutingSettingsStore.Snapshot snapshot)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ETag = $"\"{snapshot.Version.ToString(CultureInfo.InvariantCulture)}\"";
        return TypedResults.Ok(snapshot.Settings);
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
