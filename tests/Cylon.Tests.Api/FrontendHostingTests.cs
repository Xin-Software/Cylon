using System.Net;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Cylon.Tests.Api;

public sealed class FrontendHostingTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/work-items")]
    [InlineData("/projects")]
    [InlineData("/projects/knowledge")]
    [InlineData("/projects/knowledge/knowledge")]
    [InlineData("/projects/knowledge/settings/model-routing")]
    [InlineData("/knowledge")]
    public async Task FrontendRoutes_ReturnTheWebAssemblyShell(string path)
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<div id=\"app\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/knowledge?document=concept%3Aarchitecture%2Ffrontend")]
    [InlineData("/telemetry")]
    public async Task FrontendRoutes_ReturnTheWebAssemblyShellInProduction(string path)
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<div id=\"app\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownApiRoute_ReturnsProblemDetailsInsteadOfTheFrontendShell()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/unknown");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"not_found\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongApiMethod_ReturnsProblemDetailsInsteadOfTheFrontendShell()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/work-items/11111111-1111-4111-8111-111111111111/ready")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Cylon-Client", "browser");
        request.Headers.Add("Origin", "http://localhost");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"method_not_allowed\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FrameworkAsset_IsServedByTheApiHost()
    {
        using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var index = await client.GetAsync("/");
        var html = await index.Content.ReadAsStringAsync();
        var scriptPath = Regex.Match(html, "src=\"(?<path>[^\"]*blazor\\.webassembly[^\\\"]*\\.js)\"")
            .Groups["path"].Value;
        Assert.NotEmpty(scriptPath);

        using var response = await client.GetAsync(scriptPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/javascript", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task LifecyclePanelModule_ResolvesItsFingerprintedImport()
    {
        using var factory = new ApiFactory(environment: "Production");
        using var client = factory.CreateClient();
        var html = await client.GetStringAsync("/");
        var importMap = Regex.Match(html, """<script type="importmap">(?<json>.*?)</script>""",
            RegexOptions.Singleline).Groups["json"].Value;
        using var json = JsonDocument.Parse(importMap);
        var module = json.RootElement.GetProperty("imports").EnumerateObject()
            .Single(import => import.Name.EndsWith("/js/workItemPanel.js", StringComparison.Ordinal));

        using var response = await client.GetAsync(module.Value.GetString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("dialog.showModal()", await response.Content.ReadAsStringAsync());
    }
}
