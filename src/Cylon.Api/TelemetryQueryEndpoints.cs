using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Cylon.Api.WorkItems;

namespace Cylon.Api;

internal static class TelemetryQueryEndpoints
{
    public static void MapTelemetryQueryEndpoints(this WebApplication app)
    {
        app.MapDelete("/api/telemetry/traces",
                (HttpContext context, IHttpClientFactory clients, IConfiguration configuration) =>
                    Forward(context, clients, configuration, "/traces", HttpMethod.Delete))
            .WithSummary("Purge all stored traces")
            .WithDescription("Removes retained traces across all projects and senders. Buffered spans may appear later. "
                + "The request requires a matching Origin and JSON content type.")
            .DescribeOriginHeader()
            .Produces(204)
            .Produces<ApiProblemDetails>(400, "application/problem+json")
            .Produces<ApiProblemDetails>(415, "application/problem+json")
            .Produces<ApiProblemDetails>(500, "application/problem+json")
            .Produces<ApiProblemDetails>(503, "application/problem+json");
        const string pageParameters = " Use startFrom and startBefore for the time window. Use pageSize and cursor to read pages.";
        DescribePage<TraceSummary>(app.MapGet("/api/telemetry/traces",
                (HttpContext context, IHttpClientFactory clients, IConfiguration configuration) =>
                    Forward(context, clients, configuration, "/traces")))
            .WithSummary("List stored traces")
            .WithDescription("Lists global traces in order of latest matching span start time. Pass traceId to select a trace." + pageParameters);
        DescribePage<TraceSpan>(app.MapGet("/api/telemetry/traces/{traceId}/spans",
                (string traceId, HttpContext context, IHttpClientFactory clients, IConfiguration configuration) =>
                    Forward(context, clients, configuration, "/traces/" + Uri.EscapeDataString(traceId) + "/spans")))
            .WithSummary("List spans for a trace")
            .WithDescription("Returns spans for the selected trace in start time order." + pageParameters);
    }

    private static RouteHandlerBuilder DescribePage<T>(RouteHandlerBuilder route) => route
        .Produces<TracePage<T>>()
        .Produces<ApiProblemDetails>(400, "application/problem+json")
        .Produces<ApiProblemDetails>(503, "application/problem+json")
        .Produces<ApiProblemDetails>(500, "application/problem+json");

    private sealed record TracePage<T>(IReadOnlyList<T> Items, string? NextCursor);
    private sealed record TraceSummary(string TraceId, string LatestStartTime, long MatchingSpanCount);
    private sealed record TraceSpan(string TraceId, string SpanId, string StartTime, long FirstReceipt, JsonElement Payload, byte[] RawPayload);

    private static IResult Unavailable(HttpContext context, string title = "Telemetry storage is unavailable.") =>
        ApiProblems.Create(context, 503, "telemetry_storage_unavailable", title);

    private static async Task<IResult> Forward(HttpContext context, IHttpClientFactory clients, IConfiguration configuration, string path, HttpMethod? method = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var hostDirectory = configuration["Cylon:Telemetry:HostControlDirectory"];
            using var lease = hostDirectory is null ? null : await TelemetryStorageLease.Acquire(hostDirectory, timeout.Token);
            var endpoint = hostDirectory is null ? configuration["Cylon:Telemetry:StorageEndpoint"] : lease?.Endpoint;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttp ||
                !IPAddress.TryParse(baseUri.Host, out var address) || !IPAddress.IsLoopback(address) || baseUri.AbsolutePath != "/" ||
                !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment) || !string.IsNullOrEmpty(baseUri.UserInfo))
                return Unavailable(context);
            var uri = new Uri(baseUri, path + context.Request.QueryString);
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
            using var response = await clients.CreateClient("TelemetryStorage").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.BadRequest)
                return ApiProblems.Create(context, 400, "invalid_request", "The telemetry query is invalid.");
            if (!response.IsSuccessStatusCode) return Unavailable(context);
            if (method == HttpMethod.Delete) return Results.NoContent();
            const int maxBytes = 32 * 1024 * 1024 + 65536;
            if (response.Content.Headers.ContentLength > maxBytes) return Unavailable(context, "Telemetry storage returned an oversized response.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await stream.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (output.Length + count > maxBytes) return Unavailable(context, "Telemetry storage returned an oversized response.");
                output.Write(buffer, 0, count);
            }
            return Results.Bytes(output.ToArray(), "application/json");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or SocketException or UnauthorizedAccessException) { return Unavailable(context); }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { return Unavailable(context); }
    }
}
