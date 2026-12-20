using System.Text.Json;
using Cylon.Api.WorkItems;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;

namespace Cylon.Api;

internal sealed class LocalApiBoundaryMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!LocalApiConfiguration.IsLoopbackHost(context.Request.Host.Host))
        {
            await WriteProblemAsync(context, 400, "invalid_host", "The host is not allowed.");
            return;
        }

        if (IsStaticAssetRequest(context.Request))
        {
            await next(context);
            return;
        }

        if (IsWorkItemChangesStream(context.Request))
        {
            await InvokeStreamingEndpointAsync(context);
            return;
        }

        await using var buffer = new MemoryStream();
        var originalBody = context.Response.Body;
        context.Response.Body = buffer;

        try
        {
            if (IsMutation(context.Request.Method))
            {
                if (await ValidateMutationAsync(context))
                    await next(context);
            }
            else
            {
                await next(context);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (BadHttpRequestException)
        {
            buffer.SetLength(0);
            buffer.Position = 0;
            context.Response.StatusCode = 400;
            await WriteProblemAsync(context, 400, "invalid_request", "The request is invalid.");
        }
        catch
        {
            buffer.SetLength(0);
            buffer.Position = 0;
            context.Response.StatusCode = 500;
            await WriteProblemAsync(context, 500, "internal_error", "The server could not complete the request.");
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        buffer.Position = 0;
        if (context.Response.StatusCode >= 400)
        {
            var responseBody = await ReadBodyAsync(buffer);
            if (HasApiProblem(responseBody))
            {
                await originalBody.WriteAsync(responseBody, context.RequestAborted);
                return;
            }

            var statusCode = context.Response.StatusCode;
            var code = statusCode switch
            {
                400 => "invalid_request",
                404 => "not_found",
                405 => "method_not_allowed",
                413 => "request_too_large",
                415 => "unsupported_media_type",
                _ when statusCode >= 500 => "internal_error",
                _ => "request_failed"
            };
            buffer.SetLength(0);
            buffer.Position = 0;
            await WriteProblemAsync(context, statusCode, code, TitleFor(statusCode));
            return;
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(originalBody, context.RequestAborted);
    }

    private async Task InvokeStreamingEndpointAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (BadHttpRequestException) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 400;
            await WriteProblemAsync(context, 400, "invalid_request", "The request is invalid.");
        }
        catch when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 500;
            await WriteProblemAsync(context, 500, "internal_error", "The server could not complete the request.");
        }
    }

    private static bool IsWorkItemChangesStream(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && string.Equals(request.Path.Value?.TrimEnd('/'), "/api/work-items/changes", StringComparison.OrdinalIgnoreCase);

    private static bool IsStaticAssetRequest(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && !request.Path.StartsWithSegments("/api")
        && !request.Path.StartsWithSegments("/_cylon")
        && (request.Path.StartsWithSegments("/_framework")
            || request.Path.StartsWithSegments("/_content")
            || Path.HasExtension(request.Path.Value));

    private static async Task<bool> ValidateMutationAsync(HttpContext context)
    {
        var contentType = context.Request.ContentType;
        var mediaType = contentType?.Split(';', 2)[0].Trim();
        if (mediaType is null
            || (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
                && !(mediaType.StartsWith("application/", StringComparison.OrdinalIgnoreCase)
                    && mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))))
        {
            await WriteProblemAsync(context, 415, "json_required", "Mutations require a JSON content type.");
            return false;
        }

        if (context.Request.Path.StartsWithSegments("/api"))
        {
            var origin = context.Request.Headers.Origin;
            if (origin.Count == 0)
            {
                await WriteProblemAsync(
                    context,
                    400,
                    "same_origin_required",
                    "Unsafe API requests require an Origin header.");
                return false;
            }

            if (!IsSameOrigin(context, origin))
            {
                await WriteProblemAsync(
                    context,
                    400,
                    "cross_origin_request",
                    "The Origin header is not a valid same-origin value.");
                return false;
            }
        }

        return true;
    }

    private static bool IsSameOrigin(HttpContext context, StringValues origins)
    {
        if (origins.Count != 1
            || !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin)
            || origin.Scheme != context.Request.Scheme
            || !string.IsNullOrEmpty(origin.UserInfo)
            || origin.AbsolutePath != "/"
            || !string.IsNullOrEmpty(origin.Query)
            || !string.IsNullOrEmpty(origin.Fragment)
            || !LocalApiConfiguration.IsLoopbackHost(origin.Host))
            return false;

        var requestHost = context.Request.Host;
        var requestPort = requestHost.Port ?? (context.Request.IsHttps ? 443 : 80);
        return string.Equals(origin.Host, requestHost.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Port == requestPort;
    }

    private static bool IsMutation(string method) =>
        HttpMethods.IsPost(method)
        || HttpMethods.IsPut(method)
        || HttpMethods.IsPatch(method)
        || HttpMethods.IsDelete(method);

    private static async Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string code,
        string title)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers.ContentType = "application/problem+json";
        context.Response.Headers.ContentLength = null;
        var problem = new ApiProblemDetails
        {
            Type = $"https://cylon.local/problems/{code}",
            Title = title,
            Status = statusCode,
            Code = code,
            TraceId = context.TraceIdentifier
        };
        await context.Response.WriteAsJsonAsync(
            problem,
            JsonSerializerOptions.Web,
            contentType: "application/problem+json",
            cancellationToken: context.RequestAborted);
    }

    private static async Task<byte[]> ReadBodyAsync(Stream body)
    {
        body.Position = 0;
        using var buffer = new MemoryStream();
        await body.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static bool HasApiProblem(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String
                && root.TryGetProperty("traceId", out var traceId)
                && traceId.ValueKind == JsonValueKind.String;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string TitleFor(int statusCode) => statusCode switch
    {
        400 => "The request is invalid.",
        404 => "The requested resource was not found.",
        405 => "The request method is not allowed.",
        413 => "The request is too large.",
        415 => "The request content type is not supported.",
        _ when statusCode >= 500 => "The server could not complete the request.",
        _ => "The request failed."
    };
}
