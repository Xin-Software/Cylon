using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class WorkItemChildCreationTests
{
    [Fact]
    public async Task DecomposeWorkItem_SendsOneCompleteChildWithCurrentEtagAndHumanAttribution()
    {
        CapturedRequest? captured = null;
        using var http = CreateHttpClient(request =>
        {
            captured = Capture(request);
            return JsonResponse("""{"ids":["33333333-3333-4333-8333-333333333333"]}""");
        });
        var client = new CylonApiClient(http);
        var parentId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var childId = Guid.Parse("33333333-3333-4333-8333-333333333333");

        var ids = await client.DecomposeWorkItemAsync(
            parentId, "Child title", "Child description", WorkItemKind.Implementation, "\"12\"");

        Assert.Equal([childId], ids);
        Assert.Equal(HttpMethod.Post, captured!.Method);
        Assert.Equal($"/api/work-items/{parentId}/decomposition", captured.Path);
        Assert.Equal("\"12\"", captured.Headers["If-Match"]);
        Assert.DoesNotContain("X-Cylon-Client", captured.Headers.Keys);
        using var body = JsonDocument.Parse(captured.Body);
        Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
        var child = Assert.Single(body.RootElement.GetProperty("children").EnumerateArray());
        Assert.NotEqual(Guid.Empty, child.GetProperty("referenceId").GetGuid());
        Assert.Equal(parentId, child.GetProperty("parentId").GetGuid());
        Assert.Equal("Child title", child.GetProperty("title").GetString());
        Assert.Equal("Child description", child.GetProperty("description").GetString());
        Assert.Equal("implementation", child.GetProperty("kind").GetString());
        Assert.Empty(child.GetProperty("dependencies").EnumerateArray());
        Assert.Empty(child.GetProperty("verificationCriteria").EnumerateArray());
    }

    [Fact]
    public async Task DecomposeWorkItem_PreservesStaleVersionProblemDetails()
    {
        using var http = CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
        {
            Content = new StringContent(
                """{"status":412,"code":"stale_version","title":"The item changed.","detail":"Reload it.","traceId":"trace-12"}""",
                Encoding.UTF8,
                "application/problem+json")
        });
        var client = new CylonApiClient(http);

        var exception = await Assert.ThrowsAsync<CylonApiException>(() => client.DecomposeWorkItemAsync(
            Guid.NewGuid(), "Child", "", WorkItemKind.General, "\"3\""));

        Assert.Equal(HttpStatusCode.PreconditionFailed, exception.StatusCode);
        Assert.Equal("stale_version", exception.Code);
        Assert.Equal("Reload it.", exception.Detail);
        Assert.Equal("trace-12", exception.TraceId);
    }

    [Fact]
    public async Task ChildCreation_UsesLatestEtagAndReloadsParentAfterSuccess()
    {
        var requests = new List<CapturedRequest>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(Capture(request));
            return request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal)
                ? JsonResponse("""{"ids":["33333333-3333-4333-8333-333333333333"]}""")
                : WorkItemResponse(requests.Count == 3 ? 13 : 12);
        });
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");
        SetField(component, "_description", "Child description");

        await InvokeAsync(component, "CreateAsync");

        Assert.Equal("\"12\"", requests[1].Headers["If-Match"]);
        Assert.Equal("Child created. Current item and children are refreshed.", GetField<string>(component, "_notice"));
        Assert.Equal(3, requests.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"ids":[]}""")]
    [InlineData("""{"ids":["00000000-0000-0000-0000-000000000000"]}""")]
    public async Task ChildCreation_LocksWhenAcceptedResponseCannotBeRead(string responseBody)
    {
        var posts = 0;
        using var http = CreateHttpClient(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                return JsonResponse(responseBody);
            }
            return WorkItemResponse(12);
        });
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");
        SetField(component, "_description", "Retained draft");

        await InvokeAsync(component, "CreateAsync");

        Assert.True(GetField<bool>(component, "_refreshRequired"));
        Assert.Contains("reload", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("New child", GetField<string>(component, "_title"));
        Assert.Equal("Retained draft", GetField<string>(component, "_description"));
        await InvokeAsync(component, "CreateAsync");
        Assert.Equal(1, posts);

        await InvokeAsync(component, "ReloadAsync");

        Assert.False(GetField<bool>(component, "_refreshRequired"));
        Assert.Contains("Check them before another attempt", GetField<string?>(component, "_notice"));
        Assert.Equal("New child", GetField<string>(component, "_title"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task ChildCreation_LocksWhenRefreshFailsAfterSuccessfulPost(HttpStatusCode refreshStatus)
    {
        var reads = 0;
        var posts = 0;
        Guid[]? refreshedIds = null;
        using var http = CreateHttpClient(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posts++;
                return JsonResponse("""{"ids":["33333333-3333-4333-8333-333333333333"]}""");
            }
            return ++reads == 2
                ? Problem(refreshStatus, "refresh_failed", "Refresh failed.", "trace-refresh")
                : WorkItemResponse(12);
        });
        var component = CreateComponent(http);
        typeof(WorkItemChildCreation).GetProperty("OnChanged")!.SetValue(component,
            EventCallback.Factory.Create<Guid[]?>(new object(), ids => refreshedIds = ids));
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        Assert.True(GetField<bool>(component, "_refreshRequired"));
        Assert.Contains("child was created", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("refresh_failed", GetField<string?>(component, "_error"));
        Assert.Equal("", GetField<string>(component, "_title"));
        await InvokeAsync(component, "CreateAsync");
        Assert.Equal(1, posts);
        await InvokeAsync(component, "ReloadAsync");
        Assert.False(GetField<bool>(component, "_refreshRequired"));
        Assert.Contains(Guid.Parse("33333333-3333-4333-8333-333333333333"), refreshedIds!);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    public async Task ChildCreation_LocksWhenRefreshResponseIsInvalidAfterSuccessfulPost(string responseBody)
    {
        var reads = 0;
        using var http = CreateHttpClient(request =>
        {
            if (request.Method == HttpMethod.Post)
                return JsonResponse("""{"ids":["33333333-3333-4333-8333-333333333333"]}""");
            if (++reads != 2)
                return WorkItemResponse(12);
            var response = JsonResponse(responseBody);
            response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse("\"13\"");
            return response;
        });
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        Assert.True(GetField<bool>(component, "_refreshRequired"));
        Assert.Contains("child was created", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("invalid", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChildCreation_ReportsStaleVersionAndReloadsAuthoritativeParent()
    {
        var requests = new List<CapturedRequest>();
        using var http = CreateHttpClient(request =>
        {
            requests.Add(Capture(request));
            if (request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal))
                return Problem(HttpStatusCode.PreconditionFailed, "stale_version", "Parent changed.", "trace-stale");
            return WorkItemResponse(13);
        });
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        var error = GetField<string?>(component, "_error");
        Assert.Contains("stale version", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stale_version", error);
        Assert.Contains("trace-stale", error);
        Assert.True(GetField<bool>(component, "_refreshRequired"));
        Assert.Equal(2, requests.Count);

        await InvokeAsync(component, "ReloadAsync");

        Assert.False(GetField<bool>(component, "_refreshRequired"));
        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public async Task ChildCreation_ReportsDomainRejectionWithoutRetryingTheRequest()
    {
        using var http = CreateHttpClient(request => request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.BadRequest, "validation_error", "Domain rejected this child.", "trace-domain")
            : WorkItemResponse(12));
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        var error = GetField<string?>(component, "_error");
        Assert.Contains("rejected", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Domain rejected this child.", error);
        Assert.Contains("validation_error", error);
        Assert.False(GetField<bool>(component, "_refreshRequired"));
    }

    [Fact]
    public async Task ChildCreation_DoesNotMarkDefinitiveApiRejectionsAsUnknown()
    {
        using var http = CreateHttpClient(request => request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.NotFound, "work_item_not_found", "Parent not found.", "trace-not-found")
            : WorkItemResponse(12));
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        var error = GetField<string?>(component, "_error");
        Assert.Contains("API rejected child creation", error);
        Assert.Contains("work_item_not_found", error);
        Assert.DoesNotContain("outcome is unknown", error, StringComparison.OrdinalIgnoreCase);
        Assert.False(GetField<bool>(component, "_refreshRequired"));
    }

    [Fact]
    public async Task ChildCreation_LocksAfterAmbiguousServerFailure()
    {
        using var http = CreateHttpClient(request => request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.InternalServerError, "server_error", "Request failed.", "trace-server")
            : WorkItemResponse(12));
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        Assert.Contains("outcome is unknown", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.True(GetField<bool>(component, "_refreshRequired"));
    }

    [Fact]
    public async Task ChildCreation_LocksAfterTransportFailure()
    {
        using var http = CreateHttpClient(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/decomposition", StringComparison.Ordinal))
                throw new HttpRequestException("Connection closed.");
            return WorkItemResponse(12);
        });
        var component = CreateComponent(http);
        SetField(component, "_title", "New child");

        await InvokeAsync(component, "CreateAsync");

        Assert.Contains("outcome is unknown", GetField<string?>(component, "_error"), StringComparison.OrdinalIgnoreCase);
        Assert.True(GetField<bool>(component, "_refreshRequired"));
    }

    [Fact]
    public async Task ChildCreation_DisablesDomainRejectedParentsWithAnExplanation()
    {
        var item = Parent(WorkItemStatus.Done, null);
        using var http = CreateHttpClient(_ => WorkItemResponse(12));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton(new CylonApiClient(http));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<WorkItemChildCreation>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Item"] = item }));
            return content.ToHtmlString();
        });

        Assert.Contains("Cannot add a child to a Done work item.", html);
        Assert.Contains("disabled", html);
    }

    [Fact]
    public async Task ChildCreation_DisablesParentsWithAnActiveExecutionOrPendingReview()
    {
        var item = Parent(WorkItemStatus.InProgress, Guid.NewGuid());
        using var http = CreateHttpClient(_ => WorkItemResponse(12));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton(new CylonApiClient(http));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<WorkItemChildCreation>(
                ParameterView.FromDictionary(new Dictionary<string, object?> { ["Item"] = item }));
            return content.ToHtmlString();
        });

        Assert.Contains("Children cannot be added during an active execution or pending review.", html);
        Assert.Contains("disabled", html);
    }

    private static WorkItemChildCreation CreateComponent(HttpClient http)
    {
        var component = new WorkItemChildCreation();
        typeof(WorkItemChildCreation).GetProperty("Item")!
            .SetValue(component, Parent(WorkItemStatus.Backlog, null));
        typeof(WorkItemChildCreation).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(component, new CylonApiClient(http));
        return component;
    }

    private static WorkItemReadModel Parent(WorkItemStatus status, Guid? currentExecutionId) =>
        new(Guid.Parse("11111111-1111-4111-8111-111111111111"), null, "Parent", "Description", 12,
            status, WorkItemKind.General, [], [], DateTimeOffset.Parse("2026-11-09T00:00:00Z"),
            null, currentExecutionId, 0);

    private static async Task InvokeAsync(object component, string method)
    {
        var task = (Task)component.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(component, null)!;
        await task;
    }

    private static void SetField(object instance, string name, object? value) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(instance, value);

    private static T GetField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> send) =>
        new(new Handler(send)) { BaseAddress = new Uri("http://localhost/") };

    private static CapturedRequest Capture(HttpRequestMessage request) =>
        new(request.Method, request.RequestUri!.PathAndQuery,
            request.Headers.ToDictionary(header => header.Key, header => header.Value.Single()),
            request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "");

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage WorkItemResponse(int version) => new(HttpStatusCode.OK)
    {
        Headers = { ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse($"\"{version}\"") },
        Content = JsonContent.Create(new
        {
            id = "11111111-1111-4111-8111-111111111111",
            parentId = (Guid?)null,
            title = "Parent",
            description = "Description",
            version,
            status = "backlog",
            kind = "general",
            dependencies = Array.Empty<Guid>(),
            verificationCriteria = Array.Empty<object>(),
            createdAt = "2026-11-09T00:00:00Z",
            updatedAt = (DateTimeOffset?)null,
            currentExecutionId = (Guid?)null,
            attemptCount = 0
        })
    };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code, string detail, string traceId) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { code, detail, traceId }),
                Encoding.UTF8,
                "application/problem+json")
        };

    private sealed record CapturedRequest(
        HttpMethod Method,
        string Path,
        IReadOnlyDictionary<string, string> Headers,
        string Body);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}
