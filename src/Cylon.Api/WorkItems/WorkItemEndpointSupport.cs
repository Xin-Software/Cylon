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

    public static MutationContext CreateMutationContext(HttpContext context)
    {
        var clients = context.Request.Headers["X-Cylon-Client"];
        if (clients.Count != 1 || clients[0] is not ("browser" or "agent"))
            throw new InvalidLegacyClientLabelException();

        var client = clients[0];
        var actors = context.RequestServices.GetRequiredService<LocalActorIds>();
        var actor = client == "browser" ? actors.Browser : actors.Agent;
        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        return new MutationContext(actor.Value, now);
    }

    internal sealed class InvalidLegacyClientLabelException : Exception;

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
