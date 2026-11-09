using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Cylon.Tests.Api;

public sealed class ApiControlTests
{
    private const string ControlToken = "test-control-token";

    [Fact]
    public async Task ControlEndpoints_AreUnavailableWithoutConfiguredToken()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var health = await client.GetAsync("/_cylon/health");
        Assert.Equal(HttpStatusCode.NotFound, health.StatusCode);

        using var shutdown = ShutdownRequest();
        using var shutdownResponse = await client.SendAsync(shutdown);
        Assert.Equal(HttpStatusCode.NotFound, shutdownResponse.StatusCode);
    }

    [Fact]
    public async Task Health_RequiresOneMatchingControlToken()
    {
        using var factory = new ApiFactory(controlToken: ControlToken);
        using var client = factory.CreateClient();

        using var missing = await client.GetAsync("/_cylon/health");
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

        using var wrongRequest = new HttpRequestMessage(HttpMethod.Get, "/_cylon/health");
        wrongRequest.Headers.Add("X-Cylon-Control-Token", "wrong-token");
        using var wrong = await client.SendAsync(wrongRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        using var duplicateRequest = new HttpRequestMessage(HttpMethod.Get, "/_cylon/health");
        duplicateRequest.Headers.TryAddWithoutValidation(
            "X-Cylon-Control-Token",
            new[] { ControlToken, ControlToken });
        using var duplicate = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, duplicate.StatusCode);

        using var validRequest = new HttpRequestMessage(HttpMethod.Get, "/_cylon/health");
        validRequest.Headers.Add("X-Cylon-Control-Token", ControlToken);
        using var valid = await client.SendAsync(validRequest);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }

    [Fact]
    public async Task Shutdown_RequiresTokenAndMutationHeadersThenStopsHostGracefully()
    {
        using var factory = new ApiFactory(controlToken: ControlToken);
        using var client = factory.CreateClient();
        var applicationLifetime = factory.Services.GetRequiredService<IHostApplicationLifetime>();

        using var missingToken = ShutdownRequest();
        using var unauthorized = await client.SendAsync(missingToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.False(applicationLifetime.ApplicationStopping.IsCancellationRequested);

        using var wrongToken = ShutdownRequest("wrong-token");
        using var wrongTokenResponse = await client.SendAsync(wrongToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongTokenResponse.StatusCode);
        Assert.False(applicationLifetime.ApplicationStopping.IsCancellationRequested);

        using var missingClient = ShutdownRequest(ControlToken, includeClientHeader: false);
        using var rejectedMutation = await client.SendAsync(missingClient);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedMutation.StatusCode);
        Assert.False(applicationLifetime.ApplicationStopping.IsCancellationRequested);

        using var request = ShutdownRequest(ControlToken);
        using var accepted = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        await WaitForShutdownAsync(applicationLifetime.ApplicationStopping);
    }

    private static HttpRequestMessage ShutdownRequest(
        string? token = null,
        bool includeClientHeader = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/_cylon/shutdown")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        if (token is not null)
            request.Headers.Add("X-Cylon-Control-Token", token);
        if (includeClientHeader)
            request.Headers.Add("X-Cylon-Client", "agent");
        return request;
    }

    private static async Task WaitForShutdownAsync(CancellationToken stopping)
    {
        await Task.WhenAny(
            Task.Delay(Timeout.InfiniteTimeSpan, stopping),
            Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(stopping.IsCancellationRequested);
    }
}
