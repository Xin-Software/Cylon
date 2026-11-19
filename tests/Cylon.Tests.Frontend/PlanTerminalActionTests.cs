using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cylon.Application.Contracts.Plans;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.Plans;
using Cylon.Frontend.Pages;

namespace Cylon.Tests.Frontend;

public sealed class PlanTerminalActionTests
{
    private static readonly Guid PlanId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ItemId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Theory]
    [InlineData("CompletePlanAsync", PlanStatus.Draft, PlanStatus.Closed)]
    [InlineData("CompletePlanAsync", PlanStatus.Agreed, PlanStatus.Closed)]
    [InlineData("AbandonPlanAsync", PlanStatus.Draft, PlanStatus.Abandoned)]
    [InlineData("AbandonPlanAsync", PlanStatus.Agreed, PlanStatus.Abandoned)]
    public async Task TerminalAction_FromNonterminalPlanRefreshesUncheckedOutdatedPlan(
        string action, PlanStatus initialStatus, PlanStatus terminalStatus)
    {
        var calls = 0;
        using var http = CreateHttp(async request =>
        {
            calls++;
            if (calls == 1)
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                return new(HttpStatusCode.OK);
            }

            Assert.Equal(HttpMethod.Get, request.Method);
            return PlanResponse(Plan(initialStatus) with { Status = terminalStatus });
        });
        var editor = CreateEditor(http, Plan(initialStatus));

        await InvokeAsync(editor, action);

        Assert.Equal(2, calls);
        Assert.Equal(terminalStatus, Field<PlanReadModel>(editor, "_plan").Status);
        Assert.False(Property<bool>(editor, "CanEdit"));
        Assert.Null(Field<string?>(editor, "_error"));
        Assert.Contains("latest plan version is loaded", Field<string>(editor, "_success"));
        Assert.False(Field<bool>(editor, "_saving"));
    }

    [Theory]
    [InlineData("CompletePlanAsync", "title")]
    [InlineData("AbandonPlanAsync", "body")]
    [InlineData("CompletePlanAsync", "new-item")]
    [InlineData("AbandonPlanAsync", "checklist")]
    [InlineData("CompletePlanAsync", "busy")]
    [InlineData("AbandonPlanAsync", "conflict")]
    [InlineData("CompletePlanAsync", "refresh")]
    [InlineData("AbandonPlanAsync", "closed")]
    [InlineData("CompletePlanAsync", "abandoned")]
    public async Task TerminalAction_BlocksUnsavedDraftsBusyConflictRefreshAndTerminalPlans(
        string action, string state)
    {
        var calls = 0;
        using var http = CreateHttp(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var editor = CreateEditor(http, Plan(PlanStatus.Draft));
        switch (state)
        {
            case "title": Set(editor, "_titleDraft", "Unsaved title"); break;
            case "body": Set(editor, "_bodyDraft", "Unsaved body"); break;
            case "new-item": Set(editor, "_newChecklistDraft", "New item"); break;
            case "checklist": Field<Dictionary<Guid, string>>(editor, "_checklistDrafts")[ItemId] = "Edited item"; break;
            case "busy": Set(editor, "_saving", true); break;
            case "conflict": Set(editor, "_conflict", true); break;
            case "refresh": Set(editor, "_refreshRequired", true); break;
            default:
                Set(editor, "_plan", Plan(state == "closed" ? PlanStatus.Closed : PlanStatus.Abandoned));
                break;
        }

        await InvokeAsync(editor, action);

        Assert.Equal(0, calls);
        Assert.Equal(state == "title" ? "Unsaved title" : "Title", Field<string>(editor, "_titleDraft"));
        Assert.Equal(state == "body" ? "Unsaved body" : "Body", Field<string>(editor, "_bodyDraft"));
        Assert.Equal(state == "new-item" ? "New item" : "", Field<string>(editor, "_newChecklistDraft"));
        Assert.Equal(
            state == "checklist" ? "Edited item" : "Unchecked criterion",
            Field<Dictionary<Guid, string>>(editor, "_checklistDrafts")[ItemId]);
    }

    [Theory]
    [InlineData("CompletePlanAsync", HttpStatusCode.Conflict)]
    [InlineData("AbandonPlanAsync", HttpStatusCode.InternalServerError)]
    public async Task TerminalAction_FailureKeepsDraftAndDisplaysError(
        string action, HttpStatusCode statusCode)
    {
        var calls = 0;
        using var http = CreateHttp(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = JsonContent.Create(new { code = "request_failed", title = "Request failed" })
            });
        });
        var editor = CreateEditor(http, Plan(PlanStatus.Draft));

        await InvokeAsync(editor, action);

        Assert.Equal(1, calls);
        Assert.Equal("Title", Field<string>(editor, "_titleDraft"));
        Assert.Equal(PlanStatus.Draft, Field<PlanReadModel>(editor, "_plan").Status);
        Assert.NotEmpty(Field<string>(editor, "_error"));
        Assert.False(Field<bool>(editor, "_saving"));
        Assert.False(Property<bool>(editor, "CanEdit"));
    }

    [Theory]
    [InlineData(PlanStatus.Closed, "Completed")]
    [InlineData(PlanStatus.Abandoned, "Abandoned")]
    [InlineData(PlanStatus.Draft, "Draft")]
    [InlineData(PlanStatus.Agreed, "Agreed")]
    public void ClosedStatus_IsDisplayedAsCompletedInPlanListAndEditor(PlanStatus status, string label)
    {
        foreach (var componentType in new[] { typeof(Plans), typeof(PlanEditor) })
        {
            var statusLabel = componentType.GetMethod(
                "StatusLabel", BindingFlags.NonPublic | BindingFlags.Static)!;

            Assert.Equal(label, statusLabel.Invoke(null, [status]));
        }
    }

    [Fact]
    public async Task PlansPage_WithPlanQueryParameterOpensThatPlan()
    {
        var requests = new List<string>();
        using var http = CreateHttp(request =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == $"/api/plans/{PlanId:D}")
                return Task.FromResult(PlanResponse(Plan(PlanStatus.Agreed)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ApiPage<PlanReadModel>(1, 25, 0, 1, []))
            });
        });
        var page = new Plans { RequestedPlanId = PlanId };
        typeof(Plans).GetProperty("Api", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(page, new CylonApiClient(http));

        await (Task)typeof(Plans).GetMethod("OnInitializedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, null)!;

        Assert.Contains($"/api/plans/{PlanId:D}", requests);
        var selected = (Versioned<PlanReadModel>?)typeof(Plans)
            .GetField("_selectedPlan", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        Assert.Equal(PlanId, selected?.Value.Id);
    }

    private static PlanReadModel Plan(PlanStatus status) => new(
        PlanId, "Title", "Body", [new(ItemId, "Unchecked criterion", false)],
        status, 8, 4,
        status == PlanStatus.Agreed ? 3 : null,
        status == PlanStatus.Agreed ? PlanId : null,
        status == PlanStatus.Agreed ? DateTimeOffset.UtcNow : null,
        DateTimeOffset.UtcNow, null);

    private static PlanEditor CreateEditor(HttpClient http, PlanReadModel plan)
    {
        var editor = new PlanEditor();
        SetProperty(editor, "Api", new CylonApiClient(http));
        Method("SetPlan").Invoke(editor, [new Versioned<PlanReadModel>(plan, "\"8\""), true]);
        return editor;
    }

    private static HttpResponseMessage PlanResponse(PlanReadModel plan)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(plan with { Version = 9 }, options: options)
        };
        response.Headers.ETag = new("\"9\"");
        return response;
    }

    private static HttpClient CreateHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { BaseAddress = new("http://localhost/") };

    private static MethodInfo Method(string name) =>
        typeof(PlanEditor).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static Task InvokeAsync(PlanEditor editor, string name) =>
        (Task)Method(name).Invoke(editor, null)!;

    private static T Field<T>(PlanEditor editor, string name) =>
        (T)typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;

    private static T Property<T>(PlanEditor editor, string name) =>
        (T)typeof(PlanEditor).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;

    private static void Set(PlanEditor editor, string name, object value) =>
        typeof(PlanEditor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, value);

    private static void SetProperty(PlanEditor editor, string name, object value) =>
        typeof(PlanEditor).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, value);

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
