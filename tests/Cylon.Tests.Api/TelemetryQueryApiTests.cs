using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Cylon.Tests.Api;

public class TelemetryQueryApiTests
{
    [Fact]
    public async Task ApiForwardsQueriesWithoutProjectContext()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Cylon:Telemetry:StorageEndpoint", "http://127.0.0.1:12345");
            builder.ConfigureServices(services => services.AddHttpClient("TelemetryStorage")
                .ConfigurePrimaryHttpMessageHandler(() => new StubHandler()));
        });
        using var client = app.CreateClient();
        using var response = await client.GetAsync("/api/telemetry/traces?startFrom=42&pageSize=3");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/traces?startFrom=42&pageSize=3", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ApiForwardsGlobalPurgeAndReportsStorageFailure()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Cylon:Telemetry:StorageEndpoint", "http://127.0.0.1:12345");
            builder.ConfigureServices(services => services.AddHttpClient("TelemetryStorage")
                .ConfigurePrimaryHttpMessageHandler(() => new PurgeHandler()));
        });
        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/telemetry/traces");
        request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        request.Headers.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("telemetry_storage_unavailable", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ApiReportsInvalidStorageQueryAsProblem()
    {
        using var factory = new ApiFactory(hostMode: true);
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Cylon:Telemetry:StorageEndpoint", "http://127.0.0.1:12345");
            builder.ConfigureServices(services => services.AddHttpClient("TelemetryStorage")
                .ConfigurePrimaryHttpMessageHandler(() => new BadRequestHandler()));
        });
        using var client = app.CreateClient();
        using var response = await client.GetAsync("/api/telemetry/traces?pageSize=0");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("invalid_request", body);
        Assert.Contains("The telemetry query is invalid.", body);
    }

    private sealed class BadRequestHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private sealed class PurgeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal("/traces", request.RequestUri!.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.PathAndQuery) });
    }
}
