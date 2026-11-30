using Cylon.Application.Contracts;
using Cylon.Application.Contracts.Plans;
using Cylon.Application.Contracts.WorkExecutions;
using Cylon.Application.Contracts.WorkItems;
using Cylon.Application.Contracts.WorkReviews;
using Cylon.Application.Contracts.WorkActors;
using Cylon.Frontend.Api;
using Cylon.Frontend.Components.Plans;
using Cylon.Frontend.Components.WorkItems;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using MudBlazor.Services;

namespace Cylon.Tests.Frontend;

public sealed class CallerAttributionRenderingTests
{
    private static readonly Guid WorkItemId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ExecutionId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid LegacyActorId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    [Fact]
    public async Task History_ShowsCallerClaimsMetadataAndUnknownSelfReviewWithoutIdentityInference()
    {
        var execution = new WorkExecutionReadModel(
            ExecutionId, WorkItemId, null, null, 1, "provider-a", "model-a", 2,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, WorkExecutionOutcome.Succeeded, "Completed",
            new(AttributionKind.Agent, "runner", AttributionSource.Caller),
            new(AttributionKind.Human, null, AttributionSource.Caller));
        var review = new WorkReviewReadModel(
            Guid.NewGuid(), WorkItemId, ExecutionId, null, null, null,
            WorkExecutionOutcome.Succeeded, WorkReviewVerdict.Approved, [],
            null, null, null, null, 1, DateTimeOffset.UtcNow, [],
            new(AttributionKind.Agent, "reviewer", AttributionSource.Caller));

        var html = await RenderAsync<WorkItemHistory>(new Dictionary<string, object?>
        {
            ["Executions"] = new[] { execution },
            ["Reviews"] = new[] { review }
        });

        Assert.Contains("Unverified caller claim: agent", html);
        Assert.Contains("Caller-supplied label claim:", html);
        Assert.Contains("runner", html);
        Assert.Contains("Execution metadata (unverified): provider provider-a · model model-a", html);
        Assert.Contains("Completion attribution", html);
        Assert.Contains("Self-review was not determined", html);
        Assert.Contains("No identity comparison was made", html);
        Assert.Contains("Unverified caller claim: human", html);
        Assert.Contains("reviewer", html);
    }

    [Fact]
    public async Task History_ShowsUnknownLegacyAttributionAndHistoricalIdsAsClaims()
    {
        var execution = new WorkExecutionReadModel(
            ExecutionId, WorkItemId, LegacyActorId, null, 1, null, null, 1,
            DateTimeOffset.UtcNow, null, null, null,
            new(AttributionKind.Unknown, null, AttributionSource.Legacy));
        var review = new WorkReviewReadModel(
            Guid.NewGuid(), WorkItemId, ExecutionId, LegacyActorId, LegacyActorId, true,
            WorkExecutionOutcome.Succeeded, WorkReviewVerdict.Approved, [],
            null, null, null, null, 1, DateTimeOffset.UtcNow, [],
            new(AttributionKind.Unknown, null, AttributionSource.Legacy));
        var knownLegacyExecution = new WorkExecutionReadModel(
            Guid.NewGuid(), WorkItemId, null, null, 1, null, null, 1,
            DateTimeOffset.UtcNow, null, null, null,
            new(AttributionKind.Agent, null, AttributionSource.Legacy));

        var html = await RenderAsync<WorkItemHistory>(new Dictionary<string, object?>
        {
            ["Executions"] = new[] { execution, knownLegacyExecution },
            ["Reviews"] = new[] { review }
        });

        Assert.Contains("Legacy attribution claim: role unknown", html);
        Assert.Contains("Legacy attribution claim: agent", html);
        Assert.Contains($"Legacy executor ID claim: {LegacyActorId}", html);
        Assert.Contains($"Legacy reviewer ID claim: {LegacyActorId}", html);
        Assert.Contains("not recorded for this open attempt", html);
        Assert.Contains("Historical self-review claim (unverified): true", html);
        Assert.DoesNotContain($"Legacy attribution claim: {LegacyActorId}", html);
    }

    [Fact]
    public async Task History_OrdersEntriesAndOpensOnlyTheLatest()
    {
        var oldDate = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var newDate = oldDate.AddDays(1);
        var oldExecution = new WorkExecutionReadModel(
            Guid.NewGuid(), WorkItemId, null, null, 1, null, null, 1,
            oldDate, oldDate, WorkExecutionOutcome.Succeeded, "Old summary",
            new(AttributionKind.Agent, null, AttributionSource.Caller));
        var newExecution = oldExecution with { Id = Guid.NewGuid(), AttemptNumber = 2, StartedAt = newDate, Summary = "New summary" };
        var oldReview = new WorkReviewReadModel(
            Guid.NewGuid(), WorkItemId, oldExecution.Id, null, null, null,
            WorkExecutionOutcome.Succeeded, WorkReviewVerdict.Approved, [],
            null, null, null, null, 1, oldDate, [], null);
        var newReview = oldReview with { Id = Guid.NewGuid(), ReviewedAt = newDate };

        var html = await RenderAsync<WorkItemHistory>(new Dictionary<string, object?>
        {
            ["Executions"] = new[] { oldExecution, newExecution },
            ["Reviews"] = new[] { oldReview, newReview }
        });

        Assert.Contains("EXECUTION HISTORY (2)", html);
        Assert.Contains("REVIEW HISTORY (2)", html);
        Assert.True(html.IndexOf("Attempt 2", StringComparison.Ordinal) < html.IndexOf("Attempt 1", StringComparison.Ordinal));
        Assert.True(html.IndexOf(newReview.Id.ToString(), StringComparison.Ordinal) < html.IndexOf(oldReview.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "<details[^>]* open").Count);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(html, "<details").Count);
        Assert.Contains("Old summary", html);
    }

    [Fact]
    public async Task PlanAcceptance_ShowsCallerClaimAndLegacyIdWithoutCallingEitherVerifiedIdentity()
    {
        var callerPlan = Plan() with
        {
            AgreementAttribution = new(AttributionKind.Human, "decision caller", AttributionSource.Caller)
        };
        var callerHtml = await RenderPlanAsync(callerPlan);

        Assert.Contains("Unverified caller claim: human", callerHtml);
        Assert.Contains("Caller-supplied label claim:", callerHtml);
        Assert.Contains("decision caller", callerHtml);
        Assert.Contains("does not verify identity or authorize the decision", callerHtml);
        Assert.DoesNotContain("configured browser actor", callerHtml, StringComparison.OrdinalIgnoreCase);

        var legacyPlan = Plan() with
        {
            AgreedBy = LegacyActorId,
            AgreementAttribution = new(AttributionKind.Unknown, null, AttributionSource.Legacy)
        };
        var legacyHtml = await RenderPlanAsync(legacyPlan);

        Assert.Contains("Legacy attribution claim: role unknown", legacyHtml);
        Assert.Contains($"Legacy agreement actor ID claim: {LegacyActorId}", legacyHtml);
        Assert.DoesNotContain($"agreement by {LegacyActorId}", legacyHtml, StringComparison.OrdinalIgnoreCase);
    }

    private static PlanReadModel Plan() => new(
        Guid.NewGuid(), "Plan", "Body", [], PlanStatus.Agreed, 2, 4, 4,
        null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);

    private static Task<string> RenderPlanAsync(PlanReadModel plan) =>
        RenderAsync<PlanEditor>(new Dictionary<string, object?>
        {
            ["InitialPlan"] = new Versioned<PlanReadModel>(plan, "\"2\"")
        });

    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMudServices();
        services.AddSingleton<IJSRuntime, NoJavaScript>();
        services.AddSingleton<NavigationManager, TestNavigation>();
        services.AddSingleton(new CylonApiClient(new HttpClient { BaseAddress = new("http://localhost/") }));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var content = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return content.ToHtmlString();
        });
    }

    private sealed class NoJavaScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => default;
        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier, CancellationToken cancellationToken, object?[]? args) => default;
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) { }
    }
}
