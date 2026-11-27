using System.Net;
using System.Net.Sockets;

namespace Cylon.Api;

internal static class TelemetryQueryEndpoints
{
    public static void MapTelemetryQueryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/telemetry/traces", (HttpContext context, IHttpClientFactory clients, IConfiguration configuration) =>
            Forward(context, clients, configuration, "/traces"));
        app.MapGet("/api/telemetry/traces/{traceId}/spans", (string traceId, HttpContext context, IHttpClientFactory clients, IConfiguration configuration) =>
            Forward(context, clients, configuration, "/traces/" + Uri.EscapeDataString(traceId) + "/spans"));
    }

    private static async Task<IResult> Forward(HttpContext context, IHttpClientFactory clients, IConfiguration configuration, string path)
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
                return Results.Problem("Telemetry storage is unavailable.", statusCode: 503);
            var uri = new Uri(baseUri, path + context.Request.QueryString);
            using var response = await clients.CreateClient("TelemetryStorage").GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.BadRequest) return Results.BadRequest();
            if (!response.IsSuccessStatusCode) return Results.Problem("Telemetry storage is unavailable.", statusCode: 503);
            const int maxBytes = 32 * 1024 * 1024 + 65536;
            if (response.Content.Headers.ContentLength > maxBytes) return Results.Problem("Telemetry storage returned an oversized response.", statusCode: 503);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int count;
            while ((count = await stream.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (output.Length + count > maxBytes) return Results.Problem("Telemetry storage returned an oversized response.", statusCode: 503);
                output.Write(buffer, 0, count);
            }
            return Results.Bytes(output.ToArray(), "application/json");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or SocketException or UnauthorizedAccessException) { return Results.Problem("Telemetry storage is unavailable.", statusCode: 503); }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { return Results.Problem("Telemetry storage is unavailable.", statusCode: 503); }
    }
}
