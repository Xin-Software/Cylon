using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Cylon.Api;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.WorkItems;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Cylon.Api.WorkItems;

internal static class WorkItemEndpointSupport
{
    private static readonly HashSet<string> LegacyAttributionProperties =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "actorId",
            "executorId",
            "reviewerId",
            "agreedBy"
        };

    public static async Task<T?> ReadJsonAsync<T>(HttpContext context)
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(
                context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions,
                context.RequestAborted);
        }
        catch (JsonException)
        {
            return default;
        }
        catch (BadHttpRequestException)
        {
            return default;
        }
    }

    public static async Task<AuditedRequest<T>> ReadAuditedRequestAsync<T>(
        HttpContext context,
        Func<JsonElement, CallerAttribution, IResult?>? validateRoot = null)
        where T : class
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(
                context.Request.Body,
                cancellationToken: context.RequestAborted);
        }
        catch (JsonException)
        {
            return new(null, null, ApiProblems.Create(
                context,
                StatusCodes.Status400BadRequest,
                "invalid_request",
                "A valid JSON request body is required."));
        }
        catch (BadHttpRequestException)
        {
            return new(null, null, ApiProblems.Create(
                context,
                StatusCodes.Status400BadRequest,
                "invalid_request",
                "A valid JSON request body is required."));
        }

        using (document)
        {
            var root = document.RootElement;
            var attributionError = ValidateCallerAttribution(context, root, out var attribution);
            if (attributionError is not null)
                return new(null, null, attributionError);

            if (validateRoot?.Invoke(root, attribution!) is { } validationError)
                return new(null, attribution, validationError);

            T? body;
            try
            {
                body = root.Deserialize<T>(
                    context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions);
            }
            catch (JsonException)
            {
                return new(null, null, ApiProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "invalid_request",
                    "The request body is invalid."));
            }

            return new(body, attribution!, null);
        }
    }

    public static IResult? ValidateCallerAttribution(
        HttpContext context,
        JsonElement body,
        out CallerAttribution? attribution)
    {
        attribution = null;
        if (ContainsLegacyAttributionProperty(body))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "legacy_attribution_not_supported", "Legacy actor attribution fields are not supported.");
        if (body.ValueKind != JsonValueKind.Object || !TryReadCallerAttribution(body, out attribution))
            return ApiProblems.Create(context, StatusCodes.Status400BadRequest,
                "invalid_attribution", "Attribution is required and must be valid.");
        return null;
    }

    public static MutationContext CreateMutationContext(
        HttpContext context,
        CallerAttribution attribution) =>
        MutationContext.ForCaller(
            attribution,
            context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());

    private static bool ContainsLegacyAttributionProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (LegacyAttributionProperties.Contains(property.Name)
                    || ContainsLegacyAttributionProperty(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (ContainsLegacyAttributionProperty(item))
                    return true;
            }
        }

        return false;
    }

    private static bool TryReadCallerAttribution(
        JsonElement body,
        out CallerAttribution? attribution)
    {
        attribution = null;
        var attributionProperties = body.EnumerateObject()
            .Where(property => string.Equals(property.Name, "attribution", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (attributionProperties.Length != 1
            || attributionProperties[0].Value.ValueKind != JsonValueKind.Object)
            return false;

        var claim = attributionProperties[0].Value;
        var kindProperties = claim.EnumerateObject()
            .Where(property => string.Equals(property.Name, "kind", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (kindProperties.Length != 1 || kindProperties[0].Value.ValueKind != JsonValueKind.String)
            return false;

        var kind = kindProperties[0].Value.GetString() switch
        {
            "human" => AttributionKind.Human,
            "agent" => AttributionKind.Agent,
            _ => AttributionKind.Unknown
        };
        if (kind is not (AttributionKind.Human or AttributionKind.Agent))
            return false;

        var labelProperties = claim.EnumerateObject()
            .Where(property => string.Equals(property.Name, "label", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (labelProperties.Length > 1)
            return false;

        string? label = null;
        if (labelProperties.Length == 1)
        {
            if (labelProperties[0].Value.ValueKind != JsonValueKind.String)
                return false;
            label = labelProperties[0].Value.GetString();
            if (string.IsNullOrWhiteSpace(label))
                return false;
        }

        attribution = new CallerAttribution(kind, label, AttributionSource.Caller);
        return true;
    }

    public static IResult? ValidateIfMatch(HttpContext context, out int expectedVersion)
    {
        expectedVersion = 0;
        if (!context.Request.Headers.TryGetValue("If-Match", out var values))
            return ApiProblems.Create(
                context,
                StatusCodes.Status428PreconditionRequired,
                "precondition_required",
                "The If-Match header is required.");

        if (values.Count != 1)
            return InvalidPrecondition(context);

        var value = values[0];
        if (value is null
            || value.Length < 3
            || value[0] != '"'
            || value[^1] != '"'
            || value.AsSpan(1, value.Length - 2).Contains('"')
            || value[1] == '0'
            || !value.AsSpan(1, value.Length - 2).ToString().All(char.IsAsciiDigit)
            || !int.TryParse(
                value.AsSpan(1, value.Length - 2),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out expectedVersion)
            || expectedVersion <= 0)
            return InvalidPrecondition(context);

        return null;
    }

    public static bool TrySingleQuery(
        HttpContext context,
        string name,
        out string? value)
    {
        value = null;
        if (!context.Request.Query.TryGetValue(name, out StringValues values))
            return true;

        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
            return false;

        value = values[0];
        return true;
    }

    public static bool TryEnum<TEnum>(string? value, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        return value is not null
            && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            && Enum.TryParse(value, ignoreCase: true, out result)
            && Enum.IsDefined(result);
    }

    public static VerificationCriterion[] MapCriteria(VerificationCriterionRequest?[] criteria) =>
        criteria.Select(criterion =>
        {
            var value = criterion!;
            return new VerificationCriterion
            {
                Id = value.Id,
                Description = value.Description ?? string.Empty,
                VerificationMethod = value.VerificationMethod,
                VerificationHint = value.VerificationHint
            };
        }).ToArray();

    internal static RouteHandlerBuilder DescribeWorkItemETag(this RouteHandlerBuilder endpoint) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Responses ??= [];
            var response = operation.Responses.GetValueOrDefault("200") as Microsoft.OpenApi.OpenApiResponse
                ?? new Microsoft.OpenApi.OpenApiResponse { Description = "Success" };
            response.Headers ??= new Dictionary<string, Microsoft.OpenApi.IOpenApiHeader>();
            operation.Responses["200"] = response;
            response.Headers.Add("ETag", new Microsoft.OpenApi.OpenApiHeader
            {
                Description = "Quoted positive version of the returned work item.",
                Schema = new Microsoft.OpenApi.OpenApiSchema
                {
                    Type = Microsoft.OpenApi.JsonSchemaType.String,
                    Pattern = "^\\\"[1-9][0-9]*\\\"$"
                }
            });
            return Task.CompletedTask;
        });

    private static IResult InvalidPrecondition(HttpContext context) =>
        ApiProblems.Create(
            context,
            StatusCodes.Status400BadRequest,
            "invalid_precondition",
            "If-Match must contain one quoted positive integer.");
}

internal sealed record VerificationCriterionRequest(
    Guid Id,
    string? Description,
    VerificationMethod VerificationMethod,
    string? VerificationHint);

internal sealed record CallerAttributionRequest
{
    [Required]
    public required string Kind { get; init; }

    public string? Label { get; init; }

}

internal sealed record AuditedRequest<T>(
    T? Body,
    CallerAttribution? Attribution,
    IResult? Error)
    where T : class;
