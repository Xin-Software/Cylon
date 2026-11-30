using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Plans;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.Plans;

namespace Cylon.Tests.Frontend;

public sealed class PlanAcceptanceTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ItemId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static PlanReadModel Plan => new(Id, "Title", "Body", [new(ItemId, "Criterion", false)],
        PlanStatus.Draft, 8, 4, null, null, null, DateTimeOffset.UtcNow, null);

    [Fact]
    public async Task Accept_SendsSavedRevisionCallerAttributionAndQuotedETagThenRefreshes()
    {
        var calls = 0;
        using var http = Client(async request =>
        {
            if (++calls == 1)
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal($"/api/plans/{Id}/agreement", request.RequestUri!.AbsolutePath);
                Assert.False(request.Headers.Contains("X-Cylon-Client"));
                Assert.Equal("\"8\"", Assert.Single(request.Headers.IfMatch).ToString());
                Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
                Assert.Equal(4, body.RootElement.GetProperty("expectedRevision").GetInt32());
                Assert.Equal("human", body.RootElement.GetProperty("attribution").GetProperty("kind").GetString());
                return new(HttpStatusCode.OK);
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            return Response(Plan with { AgreedRevision = 4, AgreedBy = Id, AgreedAt = DateTimeOffset.UtcNow, Status = PlanStatus.Agreed });
        });
        var editor = Editor(http);
        await Invoke(editor, "AcceptPlanAsync");
        Assert.Equal(2, calls);
        Assert.Equal(4, Field<PlanReadModel>(editor, "_plan").AgreedRevision);
        Assert.False(Field<bool>(editor, "_saving"));
    }

    [Theory]
    [InlineData("title")]
    [InlineData("body")]
    [InlineData("checklist")]
    [InlineData("new")]
    [InlineData("busy")]
    [InlineData("conflict")]
    [InlineData("refresh")]
    [InlineData("closed")]
    [InlineData("abandoned")]
    public async Task Accept_BlocksUnsafeState(string state)
    {
        var calls = 0;
        using var http = Client(_ => { calls++; return Task.FromResult(Response(Plan)); });
        var editor = Editor(http);
        switch (state)
        {
            case "title": Set(editor, "_titleDraft", "Unsaved"); break;
            case "body": Set(editor, "_bodyDraft", "Unsaved"); break;
            case "new": Set(editor, "_newChecklistDraft", " "); break;
            case "checklist": Field<Dictionary<Guid, string>>(editor, "_checklistDrafts")[ItemId] = "Unsaved"; break;
            case "busy": Set(editor, "_saving", true); break;
            case "conflict": Set(editor, "_conflict", true); break;
            case "refresh": Set(editor, "_refreshRequired", true); break;
            default: Set(editor, "_plan", Plan with { Status = state == "closed" ? PlanStatus.Closed : PlanStatus.Abandoned }); break;
        }
        await Invoke(editor, "AcceptPlanAsync");
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("conflict")]
    [InlineData("timeout")]
    [InlineData("refresh")]
    [InlineData("server")]
    [InlineData("domain-conflict")]
    public async Task Accept_FailureLocksUntilExplicitReload(string failure)
    {
        var calls = 0;
        using var http = Client(_ =>
        {
            calls++;
            if (calls == 1 && failure == "conflict")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
                    { Content = JsonContent.Create(new { code = "stale_version", title = "Conflict" }) });
            if (calls == 1 && failure is "server" or "domain-conflict")
                return Task.FromResult(new HttpResponseMessage(failure == "server" ? HttpStatusCode.InternalServerError : HttpStatusCode.Conflict)
                    { Content = JsonContent.Create(new { code = "request_failed", title = "Request failed" }) });
            if (calls == 1 && failure == "timeout" || calls == 2 && failure == "refresh")
                return Task.FromException<HttpResponseMessage>(new TaskCanceledException());
            return Task.FromResult(calls == 1 ? new(HttpStatusCode.OK) : Response(Plan));
        });
        var editor = Editor(http);
        await Invoke(editor, "AcceptPlanAsync");
        var failedCalls = calls;
        await Invoke(editor, "AcceptPlanAsync");
        Assert.Equal(failedCalls, calls);
        Assert.False(Field<bool>(editor, "_saving"));
        Assert.Equal("Title", Field<string>(editor, "_titleDraft"));
        await Invoke(editor, "ReloadAsync");
        Assert.False(Field<bool>(editor, "_conflict"));
        Assert.False(Field<bool>(editor, "_refreshRequired"));
    }

    [Fact]
    public void Agreement_RemainsVisibleButOutdatedAfterRevisionChanges()
    {
        using var http = Client(_ => Task.FromResult(Response(Plan)));
        var editor = Editor(http);
        Set(editor, "_plan", Plan with { AgreedRevision = 3, AgreedBy = Id, AgreedAt = DateTimeOffset.UtcNow });
        Assert.True(Property<bool>(editor, "AgreementOutdated"));
        Assert.True(Property<bool>(editor, "CanAccept"));
    }

    private static PlanEditor Editor(HttpClient http)
    {
        var editor = new PlanEditor();
        typeof(PlanEditor).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, new CylonApiClient(http));
        Method("SetPlan").Invoke(editor, [new Versioned<PlanReadModel>(Plan, "\"8\""), true]);
        return editor;
    }

    private static HttpResponseMessage Response(PlanReadModel plan)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(plan, options: options) };
        response.Headers.ETag = new("\"9\"");
        return response;
    }
    private static MethodInfo Method(string name) => typeof(PlanEditor).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static Task Invoke(PlanEditor editor, string name) => (Task)Method(name).Invoke(editor, null)!;
    private static T Field<T>(PlanEditor editor, string name) => (T)typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
    private static T Property<T>(PlanEditor editor, string name) => (T)typeof(PlanEditor).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
    private static void Set(PlanEditor editor, string name, object value) => typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, value);
    private static HttpClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) => new(new Handler(send)) { BaseAddress = new("http://localhost/") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
