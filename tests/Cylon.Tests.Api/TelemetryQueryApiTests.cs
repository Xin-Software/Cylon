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

    private sealed class StubHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.PathAndQuery) });
    }
}
