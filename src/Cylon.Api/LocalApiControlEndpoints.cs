using Microsoft.Extensions.Hosting;

namespace Cylon.Api;

internal static class LocalApiControlEndpoints
{
    public static void MapLocalApiControlEndpoints(this WebApplication app, string? controlToken)
    {
        if (controlToken is null)
            return;

        app.MapGet("/_cylon/health", (HttpRequest request) =>
            HasControlToken(request, controlToken) ? Results.Ok() : Results.Unauthorized())
            .ExcludeFromDescription();
        app.MapPost("/_cylon/shutdown", (
            HttpContext context,
            IHostApplicationLifetime applicationLifetime) =>
        {
            if (!HasControlToken(context.Request, controlToken))
                return Results.Unauthorized();

            context.Response.OnCompleted(() =>
            {
                applicationLifetime.StopApplication();
                return Task.CompletedTask;
            });
            return Results.Accepted();
        }).ExcludeFromDescription();
    }

    private static bool HasControlToken(HttpRequest request, string controlToken)
    {
        var header = request.Headers["X-Cylon-Control-Token"];
        return header.Count == 1
            && string.Equals(header[0], controlToken, StringComparison.Ordinal);
    }
}
