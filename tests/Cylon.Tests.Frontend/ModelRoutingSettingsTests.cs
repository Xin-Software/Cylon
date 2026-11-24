using System.Net;
using System.Net.Http.Json;
using Cylon.Frontend.Api;
using Cylon.Frontend.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cylon.Tests.Frontend;

public sealed class ModelRoutingSettingsTests
{
    [Fact]
    public async Task Settings_ShowEachDifficultyAndWarnAboutStrictEnforcement()
    {
        using var client = new HttpClient(new SettingsResponse())
        {
            BaseAddress = new Uri("http://localhost")
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new CylonApiClient(client));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<ModelRouting>(ParameterView.Empty);
            return component.ToHtmlString();
        });

        Assert.Contains("Low", html);
        Assert.Contains("Medium", html);
        Assert.Contains("High", html);
        Assert.Contains("Very high", html);
        Assert.Contains("model/alias.v2", html);
        Assert.Contains("Strict model enforcement", html);
        Assert.Contains("can block all work items with configured routes", html);
        Assert.DoesNotContain("checked", html);
    }

    private sealed class SettingsResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/settings/model-routing", request.RequestUri!.AbsolutePath);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    high = "model/alias.v2",
                    strictModelEnforcement = false
                })
            };
            response.Headers.ETag = new("\"2\"");
            return Task.FromResult(response);
        }
    }
}
